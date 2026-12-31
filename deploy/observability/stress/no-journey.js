// The stress run has no journey over this platform's services yet. This text is
// journey.js's once tools/remove-service takes away a service the sample shop's
// journey needs. It refuses the run, which would measure nothing.
//
// Write your own in journey.js, under these names; stress.js says what it does
// with each.

export const OPERATIONS = [];

export const USER_ROLE = '';

export const SERVICE_ROLE = '';

export const JOURNEY = 'no journey';

export function unconfigured() {
    return ['a journey: write deploy/observability/stress/journey.js for this platform'];
}

export function refusalBefore() {
    return null;
}

export function visit() {}
