<!-- Removed with: Ordering -->
# Pricing simulator

A pricing service, simulated: a WireMock.Net server loaded with the mappings
in `mappings/`, which the adapter's own tests and
`docker-compose.external-pricing.yml` both read. It serves
[the neutral pricing protocol](../../../docs/protocols/pricing-v1.yaml), which
is the specification; this file is what a person at the keyboard needs.

## Starting it

The stack prices orders by Ordering's built-in rule, which charges nothing
beside the goods. The override puts this server in that rule's place:

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.external-pricing.yml up -d --wait
```

`up` without the override goes back to the built-in rule.

## Scripted orders

The answer is scripted by the order's code and its delivery postal code, the
two fields the service sees that a person at a checkout types. A postal code
that scripts an outage wins over any code, and a code over every other postal
code. Amounts are in minor units of whatever currency the order is in.

| Postal code | Answer |
|---|---|
| `SIM-REMOTE` | delivery at 1500 |
| `SIM-DOWN` | `503` |
| `SIM-SLOW` | a quote, after Ordering has stopped waiting |
| any other | delivery at 500 |

| Code | Answer |
|---|---|
| `SIM-TENTH` | delivery at 500, and a tenth off the goods, rounded down |
| `SIM-THREE` | delivery at 500, and 300 off the goods |
| `SIM-FREE-DELIVERY` | delivery at 500, and all of it off again |
| `SIM-ONCE` | as `SIM-THREE`, until one order has reserved it; then `422`, refused as `already-used` |
| `SIM-EXPIRED` | `422`, refused as `expired` |
| any other | `422`, refused as `unknown` |

A quote that shows each one is `POST /v1/orders/quote` with `codes` holding
it. An order is priced the same way, so it costs what the quote said, and
placing one is what reserves `SIM-ONCE`. Every commit and release is answered
`204`, and shows among the requests below.

## What it does not do

It takes one code at a time: two together are refused, naming the first. It
does not look at what the goods cost before it takes 300 off, so `SIM-THREE`
on goods below that, and `SIM-TENTH` on goods below 10, are answers the
protocol forbids, and Ordering reports the service as unavailable. It takes any
key. All it remembers is that `SIM-ONCE` was reserved, by whichever order, and
no release gives that back: `POST /__admin/scenarios/reset` or a restart does.

The server's own view is at `http://localhost:5197/__admin/mappings` and
`/__admin/requests`.
