// The stress run of deploy/observability/README.md: distinct signed-in users
// walk journey.js's visit through the gateway, and their number
// rises in steps until the platform gives out. It is NOT the SLO run and NOT
// a gate: it asserts nothing. Its stop rule, STRESS_STOP, ends it at the end
// of the first hold whose figures cross report.js's knee (`knee`, exit 108),
// or once a step's error rate passes STRESS_ABORT_ERROR_RATE (`errors`, exit
// 99). summarise.mjs turns what it writes into the per-step table and names
// the knee.
//
// It runs against the Compose stack started with
// deploy/compose/docker-compose.stress.yml (ADR-157), whose relaxed limiter
// and unpaced workers are what make the services, not the limiter or a third
// party's modelled rate, the thing measured. Against the baseline stack every
// step past the first is a wall of 429s.
//
//   # From the environment, never `-e`, for slo.js's reason.
//   export KEYCLOAK_ADMIN_PASSWORD=admin
//
//   # k6 is the override's own service, which sets BASE_URL, KEYCLOAK_URL
//   # and PROM_URL; --address turns on k6's REST API, which the knee stop reads.
//   docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.stress.yml \
//     run --rm k6 run --address 127.0.0.1:6565 \
//     <-e the variables journey.js asks for> \
//     -e STRESS_OUT=artifacts/stress/<run> \
//     deploy/observability/stress/stress.js
//
// Optional: STRESS_PROFILE, STRESS_STEPS, STRESS_RAMP_SECONDS,
// STRESS_HOLD_SECONDS, STRESS_WARMUP_SECONDS and STRESS_MAX_USERS, read by
// steps.js's plan(); STRESS_STOP; STRESS_ABORT_ERROR_RATE, whose default is
// ABORT_ERROR_RATE's below and which 0 switches off; STRESS_K6_API and
// PROM_URL, where the knee stop reads k6's figures and Prometheus's; and
// STRESS_GENERATOR, `remote` when k6 runs on a second machine (ADR-172).
import http from 'k6/http';
import exec from 'k6/execution';
import { fail, sleep } from 'k6';
import { Counter, Gauge, Rate, Trend } from 'k6/metrics';
import { randomBytes } from 'k6/crypto';
import { hashPolicy } from './keycloak.js';
import {
    CLOCK_SKEW_LIMIT_MS,
    DEFAULT_PROM_URL,
    OUTBOX_OLDEST,
    QUEUED,
    clockSkewMs,
    crossings,
    gatewayP95,
    liveRow,
    promRange,
} from './report.js';
import {
    JOURNEY,
    OPERATIONS,
    SERVICE_ROLE,
    USER_ROLE,
    refusalBefore,
    unconfigured,
    visit,
} from './journey.js';
import {
    THINK_MAX_SECONDS,
    THINK_MIN_SECONDS,
    parseAbortErrorRate,
    parseGenerator,
    parseStop,
    plan,
    setupMinutes,
    stages,
    stepAt,
    windows,
} from './steps.js';

const BASE_URL = __ENV.BASE_URL;
const KEYCLOAK_URL = __ENV.KEYCLOAK_URL;
const OUT = __ENV.STRESS_OUT;
const K6_API = __ENV.STRESS_K6_API || 'http://127.0.0.1:6565';
const PROM_URL = __ENV.PROM_URL || DEFAULT_PROM_URL;

const PLAN = plan(__ENV);
const STEPS = PLAN.steps;
const RAMP_SECONDS = PLAN.rampSeconds;
const HOLD_SECONDS = PLAN.holdSeconds;
const WARMUP_SECONDS = PLAN.warmupSeconds;
const HOLDS = windows(STEPS, RAMP_SECONDS, HOLD_SECONDS, WARMUP_SECONDS);
const STOP = parseStop(__ENV.STRESS_STOP);
const GENERATOR = parseGenerator(__ENV.STRESS_GENERATOR);

// Unset is the default; an explicit 0 never aborts. Only `errors` applies it:
// the knee rule crosses on errors far below it.
const ABORT_ERROR_RATE = STOP === 'errors' ? parseAbortErrorRate(__ENV.STRESS_ABORT_ERROR_RATE, 0.2) : 0;

// Below the gateway's own deadline would cut a request the edge was about to
// answer with a 504; above it, the 504 arrives first and is counted as a 5xx.
const REQUEST_TIMEOUT = '30s';

// Refreshed this far ahead of expiry, so a request never carries a token that
// lapses in flight; the realm's access-token lifespan sets the expiry.
const TOKEN_MARGIN_SECONDS = 30;

const OPS = [...OPERATIONS, 'token'];
const FAILURE_KINDS = ['429', '4xx', '5xx', 'timeout', 'connection'];

// Each journey request's duration, Keycloak's token calls left out, so a slow
// identity provider is reported apart from the platform it fronts.
const journeyDuration = new Trend('stress_journey_duration', true);

// The same requests' connection setup, which k6's duration leaves out, and
// their wait for a first byte, which it holds, so report.js's p95Where() can
// place a jump.
const PHASES = ['blocked', 'connecting', 'waiting'];
const journeyPhases = Object.fromEntries(PHASES.map((phase) => [phase, new Trend(`stress_journey_${phase}`, true)]));
const failures = new Counter('stress_failures');
const failed = new Rate('stress_failed');

// The judge's records, which handleSummary can read where no variable of its
// VU can: the VUs k6 ran near each hold's end, and the step a rule stopped.
const vusReached = new Gauge('stress_vus');
const kneeStop = new Counter('stress_knee_stop');
const errorStop = new Counter('stress_error_stop');

// handleSummary and k6's REST API report only the submetrics a threshold
// names, so every step's figures are named here, and each passes on any value
// but the error stop's. The judge counts that one at a hold's end, so the
// whole hold is judged however long setup() took, and k6's next threshold
// check aborts the run with its own exit code, 99.
function thresholds() {
    const named = {};

    for (const hold of HOLDS) {
        named[`stress_journey_duration{step:${hold.step}}`] = ['max>=0'];
        for (const phase of PHASES)
            named[`stress_journey_${phase}{step:${hold.step}}`] = ['max>=0'];
        named[`http_reqs{step:${hold.step}}`] = ['count>=0'];
        named[`stress_vus{step:${hold.step}}`] = ['value>=0'];
        named[`stress_knee_stop{step:${hold.step}}`] = ['count>=0'];
        named[`stress_error_stop{step:${hold.step}}`] = [{ threshold: 'count<1', abortOnFail: true }];
        named[`stress_failed{step:${hold.step}}`] = ['rate>=0'];

        for (const op of OPS)
            named[`http_req_duration{step:${hold.step},op:${op}}`] = ['max>=0'];

        for (const kind of FAILURE_KINDS)
            named[`stress_failures{step:${hold.step},kind:${kind}}`] = ['count>=0'];
    }

    return named;
}

export const options = {
    scenarios: {
        journey: {
            executor: 'ramping-vus',
            startVUs: 0,
            stages: stages(STEPS, RAMP_SECONDS, HOLD_SECONDS, WARMUP_SECONDS),
            // A step-down lets each session finish its request rather than cut it.
            gracefulRampDown: '10s',
            gracefulStop: '10s',
            exec: 'session',
        },
        // One VU beside the journey, started with it, that wakes at each hold's end.
        judge: {
            executor: 'per-vu-iterations',
            vus: 1,
            iterations: 1,
            maxDuration: `${HOLDS[HOLDS.length - 1].end + 60}s`,
            exec: 'judge',
        },
    },
    thresholds: thresholds(),
    summaryTrendStats: ['avg', 'min', 'med', 'max', 'p(95)', 'p(99)', 'count'],
    // Users are made and stock is set before the first VU starts, within the
    // minutes steps.js's setupMinutes() allows, which plan() counts in the
    // run's length.
    setupTimeout: `${setupMinutes(STEPS)}m`,
};

// One user per VU in the test: the judge's VU comes from the same pool, so
// a journey VU's idInTest can reach one past the top step.
const USERS = STEPS[STEPS.length - 1] + 1;

function userName(index) {
    return `stress-${String(index).padStart(4, '0')}`;
}

export function setup() {
    // A run with no journey or no output directory measures nothing it can report.
    const missing = ['BASE_URL', 'KEYCLOAK_URL', 'KEYCLOAK_ADMIN_PASSWORD', 'STRESS_OUT']
        .filter((name) => !__ENV[name])
        .concat(unconfigured());

    if (missing.length > 0)
        fail(`Stress run is not configured: missing ${missing.join(', ')}`);

    // A judge that cannot read its figures would drive the run past either
    // stop in silence, so it is refused before any load.
    if (http.get(`${K6_API}/v1/status`).status !== 200)
        fail(`Stress run is not configured: the stop rules read k6's REST API at ${K6_API}; ` +
            'run k6 with --address 127.0.0.1:6565');

    if (STOP === 'knee' && http.get(`${PROM_URL}/api/v1/query?query=vector(1)`).status !== 200)
        fail(`Stress run is not configured: the knee stop reads Prometheus at ${PROM_URL}`);

    // The knee stop reads Prometheus at k6's instants, and summarise.mjs places every step by them; on one
    // machine the clocks are one, so only the knee stop pays for the check there.
    if (STOP === 'knee' || GENERATOR === 'remote') {
        const sent = Date.now();
        const response = http.get(`${PROM_URL}/api/v1/query?query=time()`);
        const server = response.status === 200 ? Number(response.json('data.result.1')) : NaN;
        const skew = clockSkewMs(server, sent, Date.now());

        if (skew === null)
            fail(`Stress run is not configured: Prometheus at ${PROM_URL} did not answer time()`);

        if (Math.abs(skew) > CLOCK_SKEW_LIMIT_MS)
            fail(`Stress run is not configured: k6's clock and Prometheus's differ by ` +
                `${Math.round(Math.abs(skew))} ms, past ${CLOCK_SKEW_LIMIT_MS}; resynchronise the generator's clock`);
    }

    const realm = `${KEYCLOAK_URL}/admin/realms/commerce`;
    const admin = adminHeaders();

    // The client every user signs in through, and whose service account
    // prepares the journey. Made here rather than in realm-export.json, as the
    // SLO run's is: a deployment's realm must never carry a password-grant client.
    const client = ensureClient(realm, admin);
    const api = one(http.get(`${realm}/clients?clientId=commerce-api`, admin), 'commerce-api client');
    const held = roleOf(realm, admin, api.id, USER_ROLE);

    // Before the passwords are reset, so each is stored at the cheap hash.
    const policy = hashPolicy(http.get(realm, admin).json('passwordPolicy'));
    setPolicy(realm, admin, policy.run);

    // A fresh password a run, kept in memory: nothing written to disk holds it.
    const userPassword = hex(randomBytes(24));

    // A fresh admin token a batch: the master realm's lasts a minute, and a level's users can take longer.
    for (let first = 1; first <= USERS; first += 25)
        ensureUsers(realm, adminHeaders(), api.id, held, userPassword, first, Math.min(first + 24, USERS));

    const secret = http.get(`${realm}/clients/${client.id}/client-secret`, adminHeaders()).json('value');
    const service = tokenRequest({ grant_type: 'client_credentials', client_id: 'stress-run', client_secret: secret });

    if (service.status !== 200)
        fail(`service-account token returned ${service.status}: ${service.body}`);

    const refusal = refusalBefore(service.json('access_token'), {
        steps: STEPS,
        rampSeconds: RAMP_SECONDS,
        holdSeconds: HOLD_SECONDS,
        warmupSeconds: WARMUP_SECONDS,
    });

    if (refusal !== null)
        fail(refusal);

    return { password: userPassword, secret, policy: policy.restore, startedAt: Date.now() };
}

// k6 runs it after the knee stop's exec.test.abort() as after a finished run,
// but not after a setup() that failed, which keycloak.js's hashPolicy() allows for.
export function teardown(data) {
    setPolicy(`${KEYCLOAK_URL}/admin/realms/commerce`, adminHeaders(), data.policy);
}

function setPolicy(realm, admin, policy) {
    const response = http.put(realm, JSON.stringify({ passwordPolicy: policy }), admin);

    if (response.status !== 204)
        fail(`setting the realm's password policy returned ${response.status}: ${response.body}`);
}

function adminHeaders() {
    const response = http.post(`${KEYCLOAK_URL}/realms/master/protocol/openid-connect/token`, {
        grant_type: 'password',
        client_id: 'admin-cli',
        username: 'admin',
        password: __ENV.KEYCLOAK_ADMIN_PASSWORD,
    });

    if (response.status !== 200)
        fail(`Keycloak admin token returned ${response.status}`);

    return {
        headers: {
            Authorization: `Bearer ${response.json('access_token')}`,
            'Content-Type': 'application/json',
        },
    };
}

function one(response, what) {
    if (response.status !== 200)
        fail(`reading ${what} returned ${response.status}: ${response.body}`);

    const found = response.json();

    if (!Array.isArray(found) || found.length !== 1)
        fail(`expected one ${what}, found ${Array.isArray(found) ? found.length : 'none'}`);

    return found[0];
}

function roleOf(realm, admin, clientId, name) {
    const response = http.get(`${realm}/clients/${clientId}/roles/${encodeURIComponent(name)}`, admin);

    if (response.status !== 200)
        fail(`reading role ${name} returned ${response.status}`);

    return { id: response.json('id'), name: response.json('name') };
}

// Confidential, so its service account can hold SERVICE_ROLE, and with
// direct grants on, so a VU signs in with a password as no browser does: the
// run measures the platform behind the token, not a login page.
function ensureClient(realm, admin) {
    const query = `${realm}/clients?clientId=stress-run`;

    if ((http.get(query, admin).json() || []).length === 0) {
        const created = http.post(`${realm}/clients`, JSON.stringify({
            clientId: 'stress-run',
            enabled: true,
            publicClient: false,
            serviceAccountsEnabled: true,
            standardFlowEnabled: false,
            directAccessGrantsEnabled: true,
            // `basic` carries the mapper that writes `sub`; naming the list replaces the realm's.
            defaultClientScopes: ['basic', 'commerce-api'],
        }), admin);

        if (created.status !== 201)
            fail(`creating stress-run returned ${created.status}: ${created.body}`);
    }

    const client = one(http.get(query, admin), 'stress-run client');
    const account = http.get(`${realm}/clients/${client.id}/service-account-user`, admin).json('id');
    const api = one(http.get(`${realm}/clients?clientId=commerce-api`, admin), 'commerce-api client');

    // Granting a held role changes nothing, so this is safe on every run.
    const granted = http.post(
        `${realm}/users/${account}/role-mappings/clients/${api.id}`,
        JSON.stringify([roleOf(realm, admin, api.id, SERVICE_ROLE)]),
        admin);

    if (granted.status !== 204)
        fail(`granting ${SERVICE_ROLE} returned ${granted.status}`);

    return client;
}

// Made once, then found: a second run resets each password and grants what is
// already held. A Keycloak user's id is a GUID, which is the `sub` a row's
// owner is bound from.
function ensureUsers(realm, admin, apiId, role, password, first, last) {
    const names = [];
    for (let i = first; i <= last; i++)
        names.push(userName(i));

    const found = http.batch(names.map((name) =>
        ['GET', `${realm}/users?username=${name}&exact=true`, null, admin]));

    const ids = names.map((name, i) => {
        const match = (found[i].json() || []).find((user) => user.username === name);
        if (match)
            return match.id;

        const created = http.post(`${realm}/users`, JSON.stringify({
            username: name,
            enabled: true,
            email: `${name}@stress.invalid`,
            emailVerified: true,
            firstName: 'Stress',
            lastName: name,
            requiredActions: [],
        }), admin);

        if (created.status !== 201)
            fail(`creating ${name} returned ${created.status}: ${created.body}`);

        return created.headers.Location.split('/').pop();
    });

    const set = http.batch(ids.flatMap((id) => [
        ['PUT', `${realm}/users/${id}/reset-password`,
            JSON.stringify({ type: 'password', value: password, temporary: false }), admin],
        ['POST', `${realm}/users/${id}/role-mappings/clients/${apiId}`, JSON.stringify([role]), admin],
    ]));

    const refused = set.filter((response) => response.status !== 204);

    if (refused.length > 0)
        fail(`preparing users ${first}-${last}: ${refused.length} calls refused, the first ${refused[0].status}`);
}

// Per VU, since each VU has its own runtime: the user's tokens and when they lapse.
let signedIn = null;

function tokenRequest(form) {
    return http.post(`${KEYCLOAK_URL}/realms/commerce/protocol/openid-connect/token`, form, {
        tags: { op: 'token' },
        timeout: REQUEST_TIMEOUT,
    });
}

function bearer(data) {
    const now = Date.now() / 1000;

    if (signedIn && signedIn.accessUntil - TOKEN_MARGIN_SECONDS > now)
        return signedIn.access;

    const user = userName(exec.vu.idInTest);
    const refreshable = signedIn && signedIn.refreshUntil - TOKEN_MARGIN_SECONDS > now;

    const response = tagged('token', () => tokenRequest(refreshable
        ? {
            grant_type: 'refresh_token',
            client_id: 'stress-run',
            client_secret: data.secret,
            refresh_token: signedIn.refresh,
        }
        : {
            grant_type: 'password',
            client_id: 'stress-run',
            client_secret: data.secret,
            username: user,
            password: data.password,
        }));

    if (!record('token', response, [200])) {
        signedIn = null;
        return null;
    }

    signedIn = {
        access: response.json('access_token'),
        accessUntil: now + Number(response.json('expires_in')),
        refresh: response.json('refresh_token'),
        refreshUntil: now + Number(response.json('refresh_expires_in')),
    };

    return signedIn.access;
}

// The step tag is read at each request, because a step changes mid-session.
// It is timed from the scenario's start, which the stages count from: the
// test run's own clock also counts setup(), minutes of it at a level's top.
function tagged(op, call) {
    exec.vu.metrics.tags.step = stepAt((Date.now() - exec.scenario.startTime) / 1000, HOLDS);
    return call();
}

function kindOf(response) {
    if (response.status === 429) return '429';
    if (response.status >= 500) return '5xx';
    if (response.status >= 400) return '4xx';
    if (response.error_code === 1050) return 'timeout';
    return 'connection';
}

// True for an expected status; anything else is counted by kind, so the
// summary splits a limiter's 429 from a timeout and from a refused connection.
function record(op, response, expected) {
    const ok = expected.includes(response.status);

    if (op !== 'token') {
        journeyDuration.add(response.timings.duration, { op });
        for (const phase of PHASES)
            journeyPhases[phase].add(response.timings[phase], { op });
    }

    failed.add(!ok, { op });

    if (!ok)
        failures.add(1, { op, kind: kindOf(response) });

    return ok;
}

function think() {
    sleep(THINK_MIN_SECONDS + (Math.random() * (THINK_MAX_SECONDS - THINK_MIN_SECONDS)));
}

// A body is kept only where the session reads it, the listing's: k6 still
// reads every byte off the wire, so the timings are unchanged, but no VU holds
// or copies a response it never looks at.
function call(op, method, path, body, token, expected, responseType = 'none') {
    const params = {
        headers: { 'Content-Type': 'application/json' },
        tags: { op },
        timeout: REQUEST_TIMEOUT,
        responseType,
    };

    if (token)
        params.headers.Authorization = `Bearer ${token}`;

    const response = tagged(op, () => http.request(method, `${BASE_URL}${path}`, body, params));
    record(op, response, expected);

    return response;
}

// One visit of journey.js's, with the request, the pause and the token it is
// made of. k6 looks for a scenario's `exec` among this module's own exports.
export function session(data) {
    visit({ call, think, token: () => bearer(data) });
}

function promScalar(expr, atMs) {
    const response = http.get(`${PROM_URL}/api/v1/query?query=${encodeURIComponent(expr)}&time=${atMs / 1000}`);
    const [series] = response.status === 200 ? response.json('data.result') || [] : [];
    const value = series ? Number(series.value[1]) : NaN;
    return Number.isFinite(value) ? value : null;
}

function sleepUntil(ms) {
    if (ms > Date.now())
        sleep((ms - Date.now()) / 1000);
}

// THE STOP RULES. At each hold's end the judge reads the step's client
// figures from k6's REST API. Under `errors` it stops a step whose requests
// failed past ABORT_ERROR_RATE. Under `knee` it adds the backlog from
// Prometheus, at the hold's middle and end as summarise.mjs reads them, and
// holds the step against the one before with report.js's crossings(), the
// rule the summary's knee() applies after; a step that crossed is measured
// whole, and nothing past it runs. Its scenario starts with the journey's.
export function judge() {
    let previous = null;

    for (const hold of HOLDS) {
        const startMs = exec.scenario.startTime + (hold.start * 1000);
        const endMs = exec.scenario.startTime + (hold.end * 1000);
        const step = { step: String(hold.step) };

        // A second early, since the last hold's VUs start stopping at its end;
        // and the judge is one of the VUs k6 counts.
        sleepUntil(Math.max(startMs, endMs - 1000));
        const status = http.get(`${K6_API}/v1/status`);
        if (status.status === 200)
            vusReached.add(status.json('data.attributes.vus') - 1, step);

        sleepUntil(endMs);
        const metrics = http.get(`${K6_API}/v1/metrics`);

        if (metrics.status !== 200) {
            console.error(`judge: k6's figures for step ${hold.step} answered ${metrics.status}; step not judged`);
            continue;
        }

        const client = liveRow(hold, metrics.json('data'));

        // As knee() does, a step with no requests is neither judged nor the next one's baseline.
        if (!(client.requests > 0))
            continue;

        if (STOP === 'errors') {
            if (ABORT_ERROR_RATE > 0 && client.errorRate > ABORT_ERROR_RATE)
                errorStop.add(1, step);
            continue;
        }

        const gateway = promScalar(gatewayP95(promRange(HOLD_SECONDS)), endMs);
        const row = {
            ...client,
            gatewayP95: gateway === null ? null : gateway * 1000,
            outboxMiddle: promScalar(OUTBOX_OLDEST, (startMs + endMs) / 2),
            outboxEnd: promScalar(OUTBOX_OLDEST, endMs),
            queueMiddle: promScalar(QUEUED, (startMs + endMs) / 2),
            queueEnd: promScalar(QUEUED, endMs),
        };

        const crossed = crossings(row, previous);

        if (crossed.length > 0) {
            kneeStop.add(1, step);
            exec.test.abort(`Knee stop at step ${hold.step} (${hold.vus} VUs): ` +
                crossed.map((s) => `${s.signal}, ${s.detail}`).join('; '));
        }

        previous = row;
    }
}

function hex(bytes) {
    return Array.from(new Uint8Array(bytes), (b) => b.toString(16).padStart(2, '0')).join('');
}

// What summarise.mjs reads: the run's own clock and plan, and every per-step
// figure the thresholds above named. Of setup()'s data only its finishing time
// is read, which is when the scenario's stages start; the rest holds this
// run's password and client secret and is never written. A run whose setup()
// refused has no such time, and measured nothing to place.
export function handleSummary(data) {
    const endedAt = Date.now();
    const startedAt = (data.setup_data && data.setup_data.startedAt) || endedAt - data.state.testRunDurationMs;
    const metrics = data.metrics;

    const steps = HOLDS.map((hold) => {
        const sub = (name, tags) => metrics[`${name}{${tags}}`];
        const values = (name, tags) => (sub(name, tags) || { values: {} }).values;

        return {
            ...hold,
            journey: values('stress_journey_duration', `step:${hold.step}`),
            phases: Object.fromEntries(PHASES.map((phase) =>
                [phase, values(`stress_journey_${phase}`, `step:${hold.step}`)])),
            ops: Object.fromEntries(OPS.map((op) => [op, values('http_req_duration', `step:${hold.step},op:${op}`)])),
            failures: Object.fromEntries(FAILURE_KINDS.map((kind) =>
                [kind, values('stress_failures', `step:${hold.step},kind:${kind}`).count || 0])),
            failed: values('stress_failed', `step:${hold.step}`),
            aborted: (values('stress_error_stop', `step:${hold.step}`).count || 0) > 0,
            // Zero for a hold the judge never reached, which is no reading.
            vusReached: values('stress_vus', `step:${hold.step}`).value || null,
            kneeStop: (values('stress_knee_stop', `step:${hold.step}`).count || 0) > 0,
        };
    });

    const raw = {
        startedAt,
        endedAt,
        plan: {
            level: PLAN.level,
            stopRule: STOP,
            maxUsers: PLAN.maxUsers,
            capped: PLAN.capped,
            steps: STEPS,
            rampSeconds: RAMP_SECONDS,
            holdSeconds: HOLD_SECONDS,
            warmupSeconds: WARMUP_SECONDS,
            journey: JOURNEY,
            thinkSeconds: [THINK_MIN_SECONDS, THINK_MAX_SECONDS],
            abortErrorRate: ABORT_ERROR_RATE,
            generator: GENERATOR,
        },
        steps,
    };

    return {
        [`${OUT}/raw.json`]: JSON.stringify(raw, null, 2),
        stdout: `Stress run: ${steps.filter((s) => s.journey.count).length} of ${steps.length} steps measured; ` +
            `raw results in ${OUT}/raw.json. Next: node deploy/observability/stress/summarise.mjs ${OUT}\n`,
    };
}
