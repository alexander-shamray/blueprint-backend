// The verdict on one row of §13.7, with no k6 import, so verdict.test.js can
// run it under Node.

/**
 * The breach of a row whose value Prometheus gave, or null. An absent series
 * is a breach and not a pass: a panel is empty either way, whether the system
 * is healthy or the metric was never published (§13.6).
 */
export function rowBreach(row, value) {
    if (value === null)
        return `${row.name}: NO DATA (query returned no series)`;

    return value > row.limit ? `${row.name}: measured ${value.toFixed(4)}, limit ${row.limit}` : null;
}
