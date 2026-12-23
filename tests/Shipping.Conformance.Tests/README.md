# The carrier protocol's conformance suite

The neutral carrier protocol, version 1, asked of a carrier from the outside
([ADR-275](../../docs/backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)).
[`docs/protocols/`](../../docs/protocols/README.md) owns the protocol;
`ProtocolChecks.All` is the list of what the suite asks, each entry named for
the rule it holds, and this file owns what the suite is given and how it is
run.

## Holding a carrier to it

A carrier is whatever serves the protocol, most often a connector in front of a
real one. To hold one to the suite, write a profile for its sandbox, as below,
and run the image with its address and key:

```bash
docker run --rm \
  -v "$PWD/profile.json:/profile.json:ro" \
  -e CONFORMANCE_BASE_ADDRESS=https://carrier.example \
  -e CONFORMANCE_API_KEY \
  -e CONFORMANCE_PROFILE=/profile.json \
  ghcr.io/<owner>/<repository>/shipping-conformance:main
```

It books and cancels shipments, so the address is a sandbox's and never a
live carrier's. It exits 0 when every check held. Read the lines it prints that
begin `conformance:` beside the result: each is a scenario or a rule the
profile excused, and every check that needs it passes unasked. The image is
signed and attested as every image here is
([§15.2](../../docs/backend-architecture/15-cicd-deployment.md)); verify it
before trusting its verdict, and pin `main` or a digest.

A digest can be pulled for `CONFORMANCE_KEEP_DAYS` days after its push, a figure
[`ghcr_prune.py`](../../tools/ci-cost/ghcr_prune.py) holds, and then the prune
may delete it
([ADR-371](../../docs/backend-architecture/adr/ADR-371-a-conformance-image-outlasts-the-prunes-window-so-a-digest-a-consumer-pins-stays-2883-amending-adr-199-and-adr-259.md)).
To stay on one for longer, copy it to a registry of your own.
Whether a pull needs a login is the package's visibility, a registry setting no
workflow sets.

## What it is given

| Variable | Meaning | Default |
|---|---|---|
| `CONFORMANCE_BASE_ADDRESS` | The carrier's base address | None: the suite starts the simulator, inside this repository only |
| `CONFORMANCE_API_KEY` | The bearer key the carrier expects | With no address, [§14.1](../../docs/backend-architecture/14-local-development.md)'s local default; otherwise required |
| `CONFORMANCE_PROFILE` | Path of the profile | With no address, `simulator.profile.json` beside the binary; otherwise required |
| `CONFORMANCE_WAIT_SECONDS` | How many seconds after its booking a parcel may take to be collected, or delivered, where a check needs it | `30` |

While it waits it reads the booking once a second, oftener than Shipping does.
A setting the suite cannot run on fails the run with the reason; nothing is
skipped.

## The profile

A sandbox chooses a shipment's course by something the suite cannot know, so
the profile names the address that selects each scenario, in the shape of the
protocol's `Address`:

| Scenario | The course the address selects |
|---|---|
| `booked` | Booked, and not collected before the suite cancels it |
| `refused` | Refused with `422` |
| `delivered` | Booked, then delivered within the wait |
| `tooLate` | Booked, then collected within the wait, after which a cancellation is `409` |

[`simulator.profile.json`](simulator.profile.json) is the simulator's and the
example. A scenario the sandbox has no course for is written
`{ "excused": "<why>" }` in place of its `address`, and the top-level `excused`
object may excuse, each with a reason, the rules no address selects:

| Rule | What it asks |
|---|---|
| `ownReference` | Two shipments are booked under two references |
| `unknownReference` | A reference the carrier never gave has no events |
| `refusesKey` | A booking without the carrier's key is refused with `401` or `403`, is made once it is sent with the key, and is refused again when repeated without it |

A name the suite does not know, a scenario left out and an excuse with no
reason refuse the run. A top-level `unknownReference`, beside `scenarios`, names
a reference the carrier holds nothing under, for one that cannot be asked about
a reference made up.

## In this repository

`dotnet test --project tests/Shipping.Conformance.Tests` runs the checks on a
simulator the suite starts in process, with no daemon and without the document's
`requestTimeout`, which a loaded machine would overrun, and beside them the
suite's own tests under `Suite/`: a carrier that keeps what it is sent passes
every check with nothing excused, and each of its flaws fails the check that is
there for it, for the reason the case names. A check added to
`ProtocolChecks.All`, and a flaw added to `ReferenceCarrier`, each need a case
in `ProtocolChecksTests`, which fails until they have one. `Figures` is the
document's, and a test there compares them.

The simulator in Compose is asked the same from its network:

```bash
docker run --rm --network <the Compose network> \
  -e CONFORMANCE_BASE_ADDRESS=http://carrier-simulator \
  -e CONFORMANCE_API_KEY=local-dev-carrier \
  -e CONFORMANCE_PROFILE=simulator.profile.json \
  ghcr.io/<owner>/<repository>/shipping-conformance:main
```

The image is built with `-p:ConformanceImage=true`, which leaves out `Suite/`,
the in-process simulator and their packages (ADR-262). A check that comes to
need one of them fails the image's build and no test run.
