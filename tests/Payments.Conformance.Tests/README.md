# The payment protocol's conformance suite

The neutral payment protocol, version 2, asked of a channel from the
outside
([ADR-259](../../docs/backend-architecture/adr/ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)).
[`docs/protocols/`](../../docs/protocols/README.md) owns the protocol;
`ProtocolChecks.All` is the list of what the suite asks, each entry named
for the rule it holds, and this file owns what the suite is given and how
it is run.

## Holding a connector to it

A connector is whatever serves the protocol in front of a real provider. To
hold one to the suite:

1. Point the connector's notifications at the suite: its callback address
   is `http://<where the suite runs>:8080`, to which the connector adds the
   protocol's own route.
2. Write a profile for the connector's sandbox, as below.
3. Run the image with the connector's address, key and notification
   secret:

   ```bash
   docker run --rm -p 8080:8080 \
     -v "$PWD/profile.json:/profile.json:ro" \
     -e CONFORMANCE_BASE_ADDRESS=https://connector.example \
     -e CONFORMANCE_API_KEY -e CONFORMANCE_NOTIFICATION_SECRET \
     -e CONFORMANCE_PROFILE=/profile.json \
     ghcr.io/<owner>/<repository>/payments-conformance:main
   ```

   This repository's `payments-conformance` package is public: a pull needs
   no login. Visibility is a registry setting no workflow sets (ADR-259), so
   it is the owner's to keep, and a fork's package has its own.

It exits 0 when every check held. Read the lines it prints that begin
`conformance:` beside the result: each is a check the profile excused, and
an excused check passes. The image is signed and attested as every image
here is
([§15.2](../../docs/backend-architecture/15-cicd-deployment.md)); verify it
before trusting its verdict, and pin `main` or a digest.

A digest can be pulled for `CONFORMANCE_KEEP_DAYS` days after its push, a figure
[`ghcr_prune.py`](../../tools/ci-cost/ghcr_prune.py) holds, and then the prune
may delete it
([ADR-371](../../docs/backend-architecture/adr/ADR-371-a-conformance-image-outlasts-the-prunes-window-so-a-digest-a-consumer-pins-stays-2883-amending-adr-199-and-adr-259.md)).
To stay on one for longer, copy it to a registry of your own.

## What it is given

| Variable | Meaning | Default |
|---|---|---|
| `CONFORMANCE_BASE_ADDRESS` | The channel's base address | None: the suite starts the simulator, inside this repository only |
| `CONFORMANCE_API_KEY` | The bearer key the channel expects | The simulator driver's local default; otherwise required |
| `CONFORMANCE_NOTIFICATION_SECRET` | The secret the channel signs notifications with | The same |
| `CONFORMANCE_PROFILE` | Path of the profile | `simulator.profile.json` beside the binary under the simulator's driver; otherwise required |
| `CONFORMANCE_DRIVER` | `simulator` or `none` | `simulator` with no address, `none` with one |
| `CONFORMANCE_CHANNEL` | The channel's name in the notification route | `default` |
| `CONFORMANCE_LISTEN` | Where the suite listens for notifications | `http://127.0.0.1:0`; the image sets `http://0.0.0.0:8080` |
| `CONFORMANCE_WAIT_SECONDS` | How long a notification is waited for | `30` |

The local defaults are
[§14.1](../../docs/backend-architecture/14-local-development.md)'s, the ones
Compose gives Payments. A setting the suite cannot run on fails every check
with the reason; nothing is skipped.

## The profile

A sandbox chooses a payment's course by something the suite cannot know, so
the profile names the amount, in minor units, that selects each scenario:

| Scenario | The course the amount selects |
|---|---|
| `authorised` | A start answered `authorised` |
| `declined` | A start answered `402` |
| `captured` | A start answered `captured`, in one step |
| `actionApproved` | A start answered `action_required`, then approved: notified `authorised`, or `captured` where `holdBeforeCapture` is false |
| `actionDeclined` | A start answered `action_required`, then declined |
| `actionUnanswered` | A start answered `action_required` that gets no verdict |
| `refundSucceeded` | A payment whose refund is `accepted`, then succeeds |
| `refundFailed` | A payment whose refund is `accepted`, then fails |

[`simulator.profile.json`](simulator.profile.json) is the simulator's and
the example. A scenario the sandbox has no course for is written
`{ "excused": "<why>" }` in place of its amount, and the top-level
`excused` object may excuse, each with a reason, the rules no amount
selects: `keyReuse`, `readFollowsWrites`, `findByKey`, `refusedRedelivery`
and `unansweredRedelivery`
([ADR-262](../../docs/backend-architecture/adr/ADR-262-each-redelivery-check-is-excused-by-itself-and-the-conformance-image-carries-the-checks-alone-2426-amending-adr-259.md)).
The last two are the notification refused with `409` and the one left
unanswered, each sent again from the `actionApproved` amount. A name the
suite does not know, a scenario left out and an excuse with no reason refuse
the run. `unknownReference` names a reference the channel holds nothing
under, for a channel that cannot be asked about one made up.

## The driver

Approving a payment that waits, and settling an accepted refund, are the
provider's acts and no route of the protocol. Under `none` the channel is
expected to report by itself what the profile's amounts select, within the
wait. Under `simulator` the suite is the simulator's provider side
([ADR-249](../../docs/backend-architecture/adr/ADR-249-the-payment-simulator-calls-back-through-a-console-that-reads-its-log-and-signs-a-verdict.md))
and the address is the simulator's, admin API included; against Compose's:

```bash
docker run --rm --network <the Compose network> \
  -e CONFORMANCE_BASE_ADDRESS=http://psp-simulator \
  -e CONFORMANCE_DRIVER=simulator \
  ghcr.io/<owner>/<repository>/payments-conformance:main
```

## In this repository

`dotnet test --project tests/Payments.Conformance.Tests` runs the checks on
a simulator the suite starts in process, with no daemon, and beside them
the suite's own tests under `Suite/`: a provider that keeps what it is sent
passes every check with nothing excused, and each of its flaws fails the
check that is there for it. A check added to `ProtocolChecks.All` runs in
both without another line; a flaw added to `ReferenceProvider` needs its
case in `ProtocolChecksTests`, which fails until it has one.

The image is built with `-p:ConformanceImage=true`, which leaves out
`Suite/`, the in-process simulator and their packages (ADR-262). A check
that comes to need one of them fails the image's build and no test run.
