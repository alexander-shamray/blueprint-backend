// Run with `node --test "deploy/observability/slo/*.test.js"`.
import test from 'node:test';
import assert from 'node:assert/strict';
import { rowBreach } from './verdict.js';

const row = { name: 'Command p95 < 100 ms', limit: 0.1 };

test('a row with no series is a breach, not a pass', () => {
    assert.match(rowBreach(row, null), /^Command p95 < 100 ms: NO DATA/);
});

test('a row past its limit is a breach, and one at the limit or at zero is not', () => {
    assert.equal(rowBreach(row, 0.25), 'Command p95 < 100 ms: measured 0.2500, limit 0.1');
    assert.equal(rowBreach(row, 0.1), null);
    assert.equal(rowBreach(row, 0), null);
});
