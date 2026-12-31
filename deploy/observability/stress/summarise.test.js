// Run with `node --test "deploy/observability/stress/*.test.js"`. The subjects
// are the commit summary.json names when summarise.mjs is started from outside
// its checkout, as stack.ps1 run by path from another directory starts it, and
// the table of a run that ended before its last step.
import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { OUTCOMES } from './outcomes.js';

const here = fileURLToPath(new URL('.', import.meta.url));

/** What summarise.mjs writes from outside its checkout, over a run that measured none of these steps. */
function summaryOf(steps) {
    const elsewhere = mkdtempSync(join(os.tmpdir(), 'stress-summary-'));

    try {
        // A run that reached no step queries Prometheus for nothing, so an unreachable PROM_URL changes nothing.
        writeFileSync(join(elsewhere, 'raw.json'),
            JSON.stringify({
                plan: { steps: steps.map((s) => s.vus), rampSeconds: 30, holdSeconds: 60, journey: 'none' },
                steps,
                startedAt: 0,
                endedAt: 0,
            }));
        execFileSync(process.execPath, [join(here, 'summarise.mjs'), elsewhere],
            { cwd: elsewhere, env: { ...process.env, PROM_URL: 'http://127.0.0.1:9' }, stdio: 'pipe' });

        return {
            summary: JSON.parse(readFileSync(join(elsewhere, 'summary.json'), 'utf8')),
            table: readFileSync(join(elsewhere, 'summary.md'), 'utf8'),
        };
    } finally {
        rmSync(elsewhere, { recursive: true, force: true });
    }
}

test('the summary names the commit of the checkout holding summarise.mjs, not of the caller', () => {
    const commit = execFileSync('git', ['rev-parse', 'HEAD'], { cwd: here, encoding: 'utf8' }).trim();

    assert.equal(summaryOf([]).summary.machine.commit, commit);
});

test('a step the run ended before has a row of dashes, not a summary that fails', () => {
    const { table } = summaryOf([{ step: 1, vus: 10, start: 30, end: 90 }]);

    const server = table.slice(table.indexOf('## Server')).split('\n').filter((line) => line.startsWith('|'));
    const columns = (line) => line.split('|').length;

    assert.equal(columns(server[2]), columns(server[0]));
    assert.match(server[2], new RegExp(`^\\| 1 \\|.*(?: — \\|){${OUTCOMES.length}}$`));
});
