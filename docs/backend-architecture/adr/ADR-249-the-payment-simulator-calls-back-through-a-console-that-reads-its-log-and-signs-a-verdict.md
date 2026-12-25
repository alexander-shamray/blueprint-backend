# ADR-249 — The payment simulator calls back through a console that reads its log and signs a verdict, amending ADR-241

**Decision.** `tools/psp-simulator` is the provider side that the payment
simulator's WireMock mappings cannot be. A person or a test runs it as
`authorise` or `decline`, with `--reference` and, for a decline, `--reason`.
It reads the simulator's request log through its admin API and takes the
start that answered that reference or, with none given, the newest start
answered `action_required`. It posts
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)'s
notification for that start's amount and currency to Payments' ingress,
signed under the channel's notification secret as
`docs/protocols/README.md` describes. Once Payments answers `204`, it adds
a mapping above the static ones, so a read of that reference answers the
verdict; a second verdict replaces the first, and a pin that fails
leaves the report taken. `NotificationSigner` moves into it from
`Payments.TestSupport`, and the console and the tests sign with that one
copy. Its suite is
`Payments.Api.Tests`, against a stub of the ingress and against the
ingress itself on a real engine.
**Why.** A signed callback is an HMAC over the bytes sent, and WireMock's
templating has no helper that computes one, so it takes a program. A
console beside the container, rather than an image hosting WireMock.Net
in process, keeps the container the stock image that Compose and the tests
share at one pin and adds no Dockerfile to
[§15.1](../15-cicd-deployment.md)'s image jobs; the conformance image is a
build of its own anyway. The state is the simulator's: its log holds what
was opened and the added mapping holds the verdict. Reading the money from
the log rather than from a person's line is what keeps a report from being
answered `mismatch`. A person triggers it, not a delay after the start,
because the course that waits on its customer is the one a person is
exercising, and a verdict sent unasked would take away
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
lapse, which Compose also shows.
**Consequences.** Nothing calls back on its own: a payment that needs its
customer still lapses in Compose unless someone runs the console. It runs
on the host, against Compose's published ports, and not inside the network,
so a deployed stack has no simulated provider to call. A restart of the
container forgets what was opened and every verdict pinned, so a start made
before it cannot be reported on. A `204` is not an applied event: a verdict
that contradicts the one Payments recorded is answered `204` as a
`conflict`, and the simulator's read then follows the provider's last word
rather than Payments' record. Only the two
verdicts are offered, because they are what moves a `Pending` intent, and
ADR-241 leaves `captured` and the refund kinds unapplied to one. A
reference may still name the start of a cancelled order, and a verdict
reported for it is answered as ADR-241's table says, `late` for
`authorised`. The conformance image that ADR-241 lists as owed is still
owed; it will carry this side with the mappings.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**:
"Only the two verdicts are offered" above no longer holds. The console also
reports `refund_succeeded` or `refund_failed` for a refund the simulator
answered `accepted`, the newest or the one named by its id, and pins the read of
that payment to list the refund as settled.

**Amended by
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)**:
"The conformance image that ADR-241 lists as owed is still owed; it will carry
this side with the mappings" above no longer holds. The image exists and
carries this side as its `simulator` driver, without the mappings, which stay
Compose's; and `ProviderSide` reports under an event id it is given, so an
event not answered is sent again as the same one.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
a `captured` report moves a `Pending` intent too, so the two verdicts are not
all that does. The console still offers no `captured`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
