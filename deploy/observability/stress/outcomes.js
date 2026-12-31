// What the load was for, a column each in the summary beside the platform's own
// figures. `service` is whose series it is: tools/remove-service takes the
// entry out with that service.
const seconds = (value) => value.toFixed(1);

export const OUTCOMES = [
    {
        service: 'Ordering',
        name: 'orders.fulfilment.duration p95',
        heading: 'fulfilment p95 s',
        query: (range) =>
            `histogram_quantile(0.95, sum by (le) (rate(orders_fulfilment_duration_seconds_bucket[${range}])))`,
        format: seconds,
    },
    {
        service: 'Ordering',
        name: 'orders confirmed',
        heading: 'confirmed',
        query: (range) => `sum(increase(orders_fulfilment_duration_seconds_count[${range}])) / ` +
            `(sum(increase(orders_placed_total[${range}])) > 0)`,
        format: (value) => `${(value * 100).toFixed(1)}%`,
    },
    {
        service: 'Shipping',
        name: 'shipping.shipments.overdue',
        heading: 'shipping overdue s',
        query: (range) => `max(max_over_time(shipping_shipments_overdue_seconds[${range}]))`,
        format: seconds,
    },
    {
        service: 'Notifications',
        name: 'notifications.overdue',
        heading: 'notifications overdue s',
        query: (range) => `max(max_over_time(notifications_overdue_seconds[${range}]))`,
        format: seconds,
    },
];
