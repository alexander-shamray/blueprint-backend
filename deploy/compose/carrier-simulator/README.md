<!-- Removed with: Shipping -->
# Carrier simulator

[§3.1](../../../docs/backend-architecture/03-bounded-contexts.md)'s carrier,
simulated: a WireMock.Net server loaded with the mappings in `mappings/`,
which the adapter's own tests and this Compose unit both read. It serves the
neutral carrier protocol, version 1, which
[`docs/protocols/carrier-v1.yaml`](../../../docs/protocols/carrier-v1.yaml)
owns; this file is what a person at the keyboard needs.

It is held to the protocol by the conformance suite,
[`tests/Shipping.Conformance.Tests/`](../../../tests/Shipping.Conformance.Tests/README.md),
whose `simulator.profile.json` names the postal codes it asks with and the
three rules these mappings cannot keep, each with its reason. A mapping that
changes a course one of those codes selects is a change to that profile too.

## Scripted postal codes

The answer is scripted by the delivery address's postal code, because it is
the one field the carrier sees that a person placing a Compose order
controls:

| Postal code | Answer |
|---|---|
| `SIM-REFUSED` | the booking answers 422 `address_not_serviceable` |
| `SIM-DOWN` | the booking answers 503 |
| `SIM-SLOW` | the booking answers after a delay past `CarrierHop`'s total |
| `SIM-TRANSIT` | events: `collected` and nothing after it |
| `SIM-REVERSED` | events: `delivered` on the page before `collected` |
| `SIM-STRANGE` | events: a status nobody agreed, a timestamp decades ahead, a link on a foreign host |
| `SIM-LATE` | a cancel answers 409 `already_collected` |
| any other | booked; events `collected` then `delivered` |

The simulator holds no state, so the booking's reference is literal per
script — `crr_SIM-TRANSIT`, `crr_SIM-LATE`, and `crr_SIM-OK` for every
unscripted code — and the events and cancel mappings match on that
reference's path. The feed's timestamps are fixed for the same reason.
`SIM-STRANGE` alone is not literal: its reference is `crr_SIM-STRANGE-` and
the booking's `orderId`, so a client reads the polls of one order's feed at
that order's own path. The feed also answers the bare `crr_SIM-STRANGE`, for a
shipment booked before the reference carried the id.

## Watching each one

Place an order whose delivery postal code is one of the codes above, then
read the fulfilment and tracking workers' logs:

- `SIM-DOWN`: the fulfilment worker backs off and retries, and the shipment
  stays `Pending` for as long as the script answers 503. The script holds no
  state, so recovery is watched by editing the mapping through `/__admin`.
- `SIM-SLOW`: each attempt times out, the call is abandoned inside the total
  budget, and the row backs off as it does for `SIM-DOWN`.
- `SIM-REFUSED`: the shipment turns `Unfulfillable` with the carrier's reason.
- `SIM-TRANSIT` and `SIM-REVERSED`: tracking stops at collected, or promotes
  by rank whatever order the page arrives in.
- `SIM-STRANGE`: the page is refused whole and the poll backs off.
- `SIM-LATE`: a cancel after booking is answered too late, and the saga's
  review row is the record.

The server's own view is at `http://localhost:5191/__admin/mappings` and
`/__admin/requests`.

## Reading a booking back to its order

A booking's body is `shipmentId`, `orderId` and the address. The
`orderId` is the order's id, so the `POST /v1/shipments` entry in
`/__admin/requests` for an order is the one whose body carries it, rather than
the one nearest in time to its postal code, which two orders to one code at
once cannot tell apart. The mappings match on `postalCode` alone, and only
`SIM-STRANGE`'s answer reads the field; `HttpCarrierGatewayTests` pins the
body's whole shape, so a field added to it fails there first.
