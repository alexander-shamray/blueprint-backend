# The SMS provider protocol's conformance suite

The neutral SMS provider protocol, version 1, asked of a provider from the
outside
([ADR-285](../../docs/backend-architecture/adr/ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)).
[`docs/protocols/`](../../docs/protocols/README.md) owns the protocol;
`ProtocolChecks.All` is the list of what the suite asks, each entry named for
the rule it holds, and this file owns what the suite is given and how it is
run.

## Holding a provider to it

A provider is whatever serves the protocol, most often a connector in front of
a real aggregator. To hold one to the suite, write a profile for its sandbox,
as below, and run the image with its address and key:

```bash
docker run --rm \
  -v "$PWD/profile.json:/profile.json:ro" \
  -e CONFORMANCE_BASE_ADDRESS=https://sms.example \
  -e CONFORMANCE_API_KEY \
  -e CONFORMANCE_PROFILE=/profile.json \
  ghcr.io/<owner>/<repository>/notifications-conformance:main
```

It sends messages, so the address is a sandbox's and the numbers are ones the
sandbox takes, never a customer's. It exits 0 when every check held. Read the
lines it prints that begin `conformance:` beside the result: each is a
scenario or a rule the profile excused, and every check that needs it passes
unasked. The image is signed and attested as every image here is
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
| `CONFORMANCE_BASE_ADDRESS` | The provider's base address | None: the suite starts the simulator, inside this repository only |
| `CONFORMANCE_API_KEY` | The bearer key the provider expects | With no address, [§14.1](../../docs/backend-architecture/14-local-development.md)'s local default; otherwise required |
| `CONFORMANCE_PROFILE` | Path of the profile | With no address, `simulator.profile.json` beside the binary; otherwise required |

A setting the suite cannot run on fails the run with the reason; nothing is
skipped.

## The profile

A sandbox chooses its answer by something the suite cannot know, so the
profile names the number that selects each scenario, in E.164 with its plus
sign:

| Scenario | The answer the number selects |
|---|---|
| `accepted` | `202`, accepted |
| `refused` | `422`, refused: a number the provider will never send to |

[`simulator.profile.json`](simulator.profile.json) is the simulator's and the
example. A scenario the sandbox has no number for is written
`{ "excused": "<why>" }` in place of its `number`, and the top-level `excused`
object may excuse, each with a reason, the rules no number selects:

| Rule | What it asks |
|---|---|
| `refusesKey` | A message without the provider's key is refused with `401` or `403`, is accepted once it is sent with the key, and is refused again when repeated without it |
| `remembersId` | A repeat of an accepted or a refused message is answered as the first was, whatever its body |
| `knowsItsMessages` | A read of an id never sent is answered `404`, or `405` by a provider that serves no read |

A read of an accepted message (`GET`, ADR-294) is answered `200` with a
status word, or `404`, or `405` where the provider serves no read, and a
read without the key is refused with `401` or `403`, which is the
`refusesKey` rule's, so its excuse covers it too.

A name the suite does not know, a scenario left out, a number that is not in
E.164 and an excuse with no reason refuse the run.

## In this repository

`dotnet test --project tests/Notifications.Conformance.Tests` runs the checks
on a simulator the suite starts in process, with no daemon, and beside them
the suite's own tests under `Suite/`: a provider that keeps what it is sent
passes every check with nothing excused, and each of its flaws fails the check
that is there for it, for the reason the case names. A check added to
`ProtocolChecks.All`, and a flaw added to `ReferenceProvider`, each need a
case in `ProtocolChecksTests`, which fails until they have one. `Figures` is
the document's, and a test there compares them.

The simulator in Compose is asked the same from its network:

```bash
docker run --rm --network <the Compose network> \
  -e CONFORMANCE_BASE_ADDRESS=http://sms-simulator \
  -e CONFORMANCE_API_KEY=local-dev-sms \
  -e CONFORMANCE_PROFILE=simulator.profile.json \
  ghcr.io/<owner>/<repository>/notifications-conformance:main
```

The image is built with `-p:ConformanceImage=true`, which leaves out `Suite/`,
the in-process simulator and their packages (ADR-262). A check that comes to
need one of them fails the image's build and no test run.
