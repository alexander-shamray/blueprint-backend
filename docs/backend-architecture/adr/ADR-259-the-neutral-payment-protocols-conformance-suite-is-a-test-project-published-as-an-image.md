# ADR-259 — The neutral payment protocol's conformance suite is a test project published as an image, and a profile says what selects each scenario, amending ADR-221, ADR-234, ADR-241 and ADR-249

**Decision.** `tests/Payments.Conformance.Tests` is the conformance suite
of the protocol
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
versions. `ProtocolChecks.All` is its list: each entry is one rule of
`docs/protocols/payment-provider-v2.yaml` or of the README beside it, asked
of a channel over HTTP by a client written from that document, in a project
that references nothing of Payments. What a channel sends back arrives at a
listener that serves the ingress route of
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md),
checks the signature under the channel's secret and answers as that README's
table has it; to see a redelivery it answers one first delivery `409` and
cuts another off unanswered. The suite takes the channel's address, key,
notification secret and name from the environment, and its README owns that
table.
**A profile says what selects each scenario.** It is a JSON file naming,
for each of the suite's scenarios, the amount that makes the channel's
sandbox take that course, or excusing the scenario with a reason; it may
excuse, with a reason, each of three rules no amount selects. A name the
suite does not know, a scenario neither given nor excused, and an excuse
with no reason refuse the run. An excused check passes, says its reason in
its own output, and every run prints each excuse once. **The provider's own
acts are an optional driver**: `simulator` is
[ADR-249](ADR-249-the-payment-simulator-calls-back-through-a-console-that-reads-its-log-and-signs-a-verdict.md)'s
provider side, called in process, and `none` leaves the channel to report
by itself what the profile's amounts select.
**It runs on the simulator in `dotnet test Platform.slnx`**: given no
address it starts the simulator in process over Compose's mappings, with
`simulator.profile.json` and no daemon, in the unit stage. Given no address
outside the repository it fails. The checks have a suite of their own in the
same project: a provider that keeps what it is sent passes every check with
nothing excused, and each of its flaws fails the check that is there for it.
**It is published as the image `payments-conformance`**, from the
Dockerfile beside the project, as one more leg of `ci.yml`'s image matrix
under a filter of its own, so it is built with an SBOM on a pull request and
pushed, signed, attested and tagged `main` on `main` as
[ADR-109](ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md)
and
[ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)
have every image. Its entry point runs the protocol's checks alone.
`pipeline-gate images` reads `tests/` beside `src/`, and Dependabot's docker
entry names the directory.
**Why.** A written protocol that only this repository's adapter and
simulator are held to says nothing about a connector written elsewhere, and
`ProtocolDocumentTests` holds the adapter to the document, not a provider. A
test project is already an executable, so one project is the suite CI runs
and the image another repository pulls, and the two cannot differ. A real
sandbox selects a course by a test card or a magic amount the suite cannot
know, so the amounts are an input; and a sandbox need not offer every
course, so a scenario can be set aside, but only by name and with a reason a
reviewer reads. A skipped test would say the same more loudly and is not
used: a skip fails open, as [§12.4](../12-test-strategy.md) argues from a
missing daemon, and no suite here has one. The simulator's mappings
keep nothing, so it cannot refuse a reused key, follow a write in its read or
find a start by its key; a suite that asserted only what the simulator does
would hold a connector to the simulator's habits, which is why those three
rules are excusable and the simulator's profile excuses exactly them. A
check the simulator is excused from would be code nothing runs, so the
suite's own provider runs every check and breaks each rule once. The
matrix leg, not a workflow of its own, is what gives the image the
signature and attestations a consumer verifies without a second copy of
those steps.
**Consequences.** CI never asks the simulator the three excused rules; only
the suite's own provider is asked them, and a connector that copies the
simulator fails them. A result is as strong as its profile: an excuse
passes, so whoever holds a connector to the suite reads the profile and the
excuses the run printed, not the count. No driver is offered for a sandbox
whose payer is a person; such a connector excuses the scenarios that wait on
one or names amounts its sandbox settles unasked. The two redelivery checks
share the approval's scenario and are excused only with it, and each waits
`CONFORMANCE_WAIT_SECONDS`, so a channel that sends again after an hour
fails them. A redelivery is compared by its event id, kind and amount, since
the simulator's driver stamps `occurredAt` anew. A channel that states no
hold before capture excuses the scenarios that open an authorisation, and
the capture, void and refund checks then run nothing. The listener has to be
reachable from the channel, so a connector under test is one whose callback
address can be set. The signature is checked with `NotificationSigner`, the
sender's copy; `NeutralProtocolTests`' worked example is what holds that
copy to the README.

No chart rolls the image and `deploy.yml` never verifies it: a consumer
verifies the signature itself and pulls `main` or a digest. Once
[ADR-199](ADR-199-a-scheduled-prune-keeps-what-a-rollout-named-1900-amending-adr-071-and-adr-134.md)'s
prune is opted in, a digest a connector's repository pinned goes after the
window as any adopter's does, and `main` stays. Whether another repository
can pull the package rests on its visibility in the registry, which no
workflow here sets. The image carries the simulator's engine and the
suite's own tests and runs neither; run directly, a test assembly is
xUnit's own runner and not the platform `dotnet test` drives, so the entry
point selects by `-namespace`. The image builds and the matrix leg is in
place; its first push is `main`'s first run after this lands. `ProviderSide`
gains an overload that takes the event id, so a sender left unanswered
sends its event again as the same one.

Of the acquiring design's section 6.4, a late approval after a cancellation
is not a scenario here: it is Payments' handling, which
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)
owns, and a channel does nothing differently for it.

**Amended by
[ADR-262](ADR-262-each-redelivery-check-is-excused-by-itself-and-the-conformance-image-carries-the-checks-alone-2426-amending-adr-259.md)**:
each redelivery check is a rule a profile excuses by itself, beside the three
named above, and excusing the approval still excuses both. The image no longer
carries the suite's own tests or the simulator it starts in process.

**Amended by
[ADR-371](ADR-371-a-conformance-image-outlasts-the-prunes-window-so-a-digest-a-consumer-pins-stays-2883-amending-adr-199-and-adr-259.md)**:
a digest a connector's repository pinned stays for `CONFORMANCE_KEEP_DAYS`, not
for the window every other image has.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
