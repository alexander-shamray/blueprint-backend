// The SLO run has no journey over this platform's services yet. This text is
// journey.js's once tools/remove-service takes away a service the sample shop's
// journey needs. It refuses the run, since one that drives nothing would pass.
//
// Write your own in journey.js, under these names; slo.js says what it does with
// each.

export const SCENARIOS = {
    nothing: { executor: 'per-vu-iterations', vus: 1, iterations: 1, exec: 'nothing' },
};

export const THRESHOLDS = {};

export const RECORDED = [];

export function unconfigured() {
    return ['a journey: write deploy/observability/slo/journey.js for this platform'];
}

export function refusalBefore() {
    return null;
}

export function nothing() {}

export function rows() {
    return [];
}

export function breachAfterSettling() {
    return null;
}
