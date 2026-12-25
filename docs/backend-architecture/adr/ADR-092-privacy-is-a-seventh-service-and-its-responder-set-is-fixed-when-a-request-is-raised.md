# ADR-092 — Privacy is a seventh service, and its responder set is fixed when a request is raised

**Decision.** The erasure choreography [§11.7](../11-identity-authorization.md)
draws gets its tracker as a **seventh bounded context, `Privacy`**, with a
database of its own and two hosts: an API that raises a request for a staff
principal, and a worker that consumes the completions and sweeps for an
overdue request. Its one aggregate is `ErasureRequest`, holding the subject,
the **responder set as it stood when the request was raised**, the
completions received and a status of open, closed or overdue. The responder
set is configuration read once, so a later change moves no request already
open; a completion from a name outside a request's set is recorded, flagged
and never counted. Nothing closes an overdue request by itself: an operator
reissues it under the same `RequestId` and a fresh `MessageId`, and every
consumer is idempotent on the request, not on the message.

**Each holder's step is decided here where the data map had none.** Ordering
deletes the buyer's `OrderSummaries` rows beside anonymising `Orders`;
Payments anonymises `PaymentOrders.CustomerId` and keeps the money;
Notifications deletes its order records and the subject's waiting notices
beside its contact rows, and anonymises the ended log rows; the BFF deletes
the subject's `bff.Orders` rows. Shipping's delete is
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s.
Each is one transaction in the holder's database that writes its audit row
and stages its completion through the outbox, bar the BFF, which has no
outbox and publishes directly after its commit; a crash between the two is
silence, which an overdue request exists to catch.

**The request carries the subject's id and nothing else about the subject.**
`PersonalDataDeleteRequested` holds a `SubjectId` as `OrderPlaced` holds a
`CustomerId`: an identifier, which
[ADR-035](ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)
allows and calls personal data all the same. It adds no name, mailbox or
address. So the broker, the request's outbox row and any copy parked in an
`_error` or `_skipped` queue hold the id until they age out, exactly as they
hold it for every order event, and the choreography lists them with the other
things it cannot reach. Each holder's audit record carries
`SHA-256(RequestId ‖ SubjectId)` and never the id, so two requests for one
person do not link; Privacy replaces the id on its own row with that hash
when the request closes.

**Why.** Silence is the one outcome a choreography cannot tell from success,
and a tracker has to notice it: it needs state that outlives a process, a
clock and an escalation. An operator command that keeps that state has a
database and a retry rule and is a service without
[§4.2](../04-solution-structure.md)'s boundaries around it. A responder set
read afresh would let a configuration change close a request on fewer
answers than it was raised with, which is silence read as success by another
route.

**Consequences.** A seventh service to build, deploy and keep a broker
account for, whose only job is to be certain something happened. Its own
table holds personal data until a request closes, so it is a row in
[`docs/personal-data.md`](../../personal-data.md) and a request that never
closes keeps the id. A holder missing from the responder set fails as
silence; the journey test, not the service, is what notices. The contracts
are in `Common.Contracts.Privacy.V1`, and `PersonalDataDeleteCompleted` has
five publishers and one owner: this ADR puts it with Privacy, which consumes
it and whose responder set is its vocabulary. The
consumers ship a release before the producer, as
[§9.2](../09-messaging.md) requires, which is why the service is the fifth
of six pull requests.

**Amended by [ADR-094](ADR-094-a-holder-reports-its-erasure-by-sending-to-privacys-queue-and-does-not-publish-it.md).**
A holder sends its completion to Privacy's queue and does not stage it through
an outbox, so the paragraph above on each holder's transaction and the BFF's
exception no longer hold, and the completion has one sender per holder and not
five publishers. Notifications never had an outbox either, so the atomicity
that paragraph described held for three services and not four.

**Ordering takes the id off its order summaries and does not delete them.**
A row carries the counted-once flags of [§13.3](../13-observability.md), which
a delete would reset for a replayed event to count again; the row holds no
other personal data
([`docs/personal-data.md`](../../personal-data.md)).

**Privacy is one host, not two.** The completions consumer and the overdue
sweep run as hosted services inside the API's process, so there is no worker
to build, ship or give a chart of its own, and the first sentence of the
decision above no longer holds. The cost is that a staff request and the
sweep scale together, which the service's volume makes no difference to: its
replicas all sweep, and a request marked twice is marked once.

**Retention.** A closed request's row is kept for ever and has no window,
as [ADR-095](ADR-095-a-closed-erasure-request-is-kept-as-the-evidence-and-has-no-retention-window.md)
decides.

**Shipping closes the window the broadcast leaves.** Every holder answers
on its own clock, and [ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
had sequenced a reader after its owner for one reason: until Ordering has
anonymised an order it still gives the fulfilment worker the subject's address,
and a worker that saves it back does so after Shipping has reported done. Here
the sequence is not drawn, so Shipping asks its own audit rows after it saves.
`IErasedSubjects` recomputes each row's hash for the customer the owner named,
under that row's own request id as `PersonalDataErasure.HashSubject` salts it,
and a match deletes the row again and ends the shipment as
`personal_data_erased`, nothing booked. Asked after the save, an erasure that
commits at any moment either finds the row to delete or is seen by the check.
The audit row keeps no customer id, and the cost is a scan of
a table that has no window ([ADR-095](ADR-095-a-closed-erasure-request-is-kept-as-the-evidence-and-has-no-retention-window.md)).

**Amended by [ADR-136](ADR-136-an-operator-may-amend-an-unclosed-erasure-requests-responder-set-recorded-with-who-when-and-why-1177-amending-adr-092.md).**
The set is fixed when a request is raised against the configuration, and an
operator may still change it on one unclosed request, recorded with who did
it, when and why. Nothing closes an overdue request by itself still: beside
a reissue that brings the last answer, an amendment that removes the holders
still missing closes it.

**Amended by [ADR-139](ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md).**
Shipping's check no longer scans the whole table: it asks the rows still
open and those whose request closed after its shipment was created, less a
margin, which a close Privacy now publishes lets each holder stamp.

**Amended by
[ADR-141](ADR-141-payments-keeps-the-erasure-requests-an-order-was-placed-under-and-its-erasure-spares-that-order-1322-amending-adr-092.md)**,
under which Payments' step leaves an order whose request ids list the request
being handled, and a placement is checked against Payments' own audit rows.

**Amended by [ADR-276](ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md).**
A request is about one kind of subject, and what this record says of the set
holds for each kind. A worker's holder may answer that it keeps a record past
the request, and is counted when the request admits the date.

**Amended by [ADR-366](ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)**:
Receipts is a sixth holder of a customer's data, named `receipts`.

**Amended by
[ADR-374](ADR-374-a-signed-in-customer-raises-their-own-erasure-request-2897-amending-adr-058-adr-092-and-adr-095.md)**:
a signed-in customer raises a request about themselves, with no permission, so a
staff principal is no longer the only one who may raise one.

**Amended by [ADR-390](ADR-390-notifications-keeps-one-key-per-erased-subject-so-a-check-need-not-try-every-request-3024-amending-adr-092-and-adr-139.md).**
Notifications also keeps one salted hash per erased subject, apart from the
audit rows and naming no request, so two requests for one person still do not
link.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
