# ADR-338 — A picking service's commands have a queue of their own, which an account outside the platform may be granted (#2755), amending ADR-278, ADR-314, ADR-319 and ADR-330

**Decision.** Ordering takes `AmendOrder` and `MarkOrderPacked` on a queue of
their own, `ordering-picking-commands`, and no longer on `ordering-commands`.
It takes nothing else there: a message of any other type is parked in
`ordering-picking-commands_skipped`. A picking service sends both to
`exchange:ordering-picking-commands`, whether it is the platform's or an
adopter's. An account outside the platform may be granted `configure` and
`write` on that name, and never `read`, as a fourth part beside the three of
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md).
`check_permissions.py` reads the part off the grant, owes it whole, and refuses
such an account every other command queue as before, `privacy-completions`
apart. `deploy/compose/rabbitmq/outside-picking.json` is the part alone, judged
in CI as the other two examples are. Where
[ADR-314](ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md),
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)
and
[ADR-330](ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md)
say `ordering-commands` of either command, read: `ordering-picking-commands`.
Where ADR-278 says an outside account writes no command queue but
`privacy-completions`, read: and this one.
**Why.** An adopter whose picking service keeps its own tasks cannot use the
packing workspace, whose claim belongs to a person, and its account could write
no queue either command was read from. With the packing step on, an order it had
packed stayed `Confirmed` and was never shipped. A grant on `ordering-commands`
would have been the shorter change, but the broker's grant names a queue and
not a message, and that queue also takes `ConfirmOrder`, `CancelOrder`,
`MarkOrderShipped` and `FlagOrderForReview`: an outside service could have
confirmed an order nobody paid for. Every command read off a queue is the
system's own ([§9.4](../09-messaging.md)), so what a queue takes is what its
senders are trusted with. The two picking commands can be trusted to such a
service: an amendment never passes the amount held, and passes a line's bound
only where the customer accepts it
([ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)),
and a packing only ends the time the order may change. A route over HTTP would
have needed a claim with no person to hold it, or a second way past the claim.
One queue serves both kinds of sender, because Ordering, which consumes it,
sends nothing there, so no sender's account holds the `read` that a `queue:`
send takes
([ADR-190](ADR-190-holders-send-to-privacys-exchange-and-fault-reads-stop-at-consumed-namespaces-1682-1683-amending-adr-036-and-adr-094.md)).
**Consequences.** Whatever is bound to this queue later, an outside service may
send, so a command for Ordering's own use goes on the other. The grant is for
every order: the account can amend or pack one that a packer holds, as ADR-330
says of any picking service, and one that another picking service is working on.
`configure` lets it delete the queue, the residual
[ADR-273](ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)'s
responder has on Privacy's. A picking service is started only once this release
of Ordering has run, which is what declares the queue: before that, a send
declares an exchange with nothing bound to it and the command is lost. Either
command still on `ordering-commands`, or dead-lettered from it, is replayed to
the new queue by hand. None is expected: Ordering sends neither, and the broker
gate refuses a second sender to a queue that Ordering addresses by `queue:`, as
it does that one. A refusal still tells its sender nothing (ADR-319), so an
outside service learns the outcome from the events its grant names.

> **The broker gate refuses less than this record says since #2742, and nothing
> above has been edited.** A queue's own service sending to it by `queue:` no
> longer keeps a second platform service off it, because that service reads the
> queue anyway; a peer sending by `queue:` beside another sender is still
> refused. Neither picking command is expected on `ordering-commands` even so,
> since nothing sends one there.

**Amended by
[ADR-394](ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)**:
the queue takes `CancelUnfilledOrder` beside the two.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
