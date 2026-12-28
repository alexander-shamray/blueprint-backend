# ADR-294 — An SMS notice waits Accepted for its provider's delivery status (#2505), amending ADR-052 and ADR-270

**Decision.** A text the SMS provider takes is no longer `Sent` at once: its
`NotificationLog` row moves to **`Accepted`**, which is not terminal, and
`SmsReceiptWorker` reads its status from the provider until the status ends
it. [`sms-provider-v1.yaml`](../../protocols/sms-provider-v1.yaml) gains the
read, `GET /v1/messages/{id}` under the notice's id, answering one word:
`delivered` ends the row in the new terminal state **`Delivered`**, `failed`
ends it `Undeliverable` with `NotificationReasons.NotDelivered`, and
`accepted`, any word the document does not name, a `404` or a `405` leave
it `Accepted`, read again a `pollInterval` later. The reads stop
`readAfterExpiry` past the time the message gives up, which is
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s
give-up age from the row's creation, and a row still `Accepted` then ends
`Sent`, which keeps the one meaning
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)
gave it: the provider took the message, and nothing is known of the handset.
So a text still `Accepted` when its reads stop ends `Sent`, never `gave_up`.
Both figures, and how many texts a replica reads at once, are the document's
`x-caller`, held by a test to the code: the two figures to
`SmsReceiptWorker`'s constants, which no option moves, and the count to the
default `SendPacing` binds, which with the reads' lease and tick only
[ADR-157](ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)'s
stress override raises, a fifth loop beside its four; a read that met a
fault backs off no sooner than a `pollInterval` either, and
`notifications.overdue` ages the reads' due rows beside the sends'. An
`Accepted` row has no `CompletedAt`, so the log purge passes it, the erasure
anonymises it as it does an ended row, and nothing but the reads moves it.
The reads are a loop of their own beside the send pass, claimed by an index
filtered to `Accepted`, and the provider's breaker parks both.
**Why.** `Sent` said that the provider took a text, which is not that a
customer saw it, and the fallback to a second provider that ADR-270 still
owes needs to know a text failed before it hands the notice to anyone else:
handed over on an unknown answer, it is the duplicate the id prevents
within one provider. The platform reads rather than takes a callback, as
Shipping reads its carrier ([ADR-275](ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)):
no ingress, no signature and no network policy for an inbound call, and a
connector in front of an aggregator that only calls back keeps what it is
sent and serves it to the read. The read is version 1's, not a version 2,
under the rule [`README.md`](../../protocols/README.md) states, because a
provider that serves no read answers `404`, or `405` on the route it holds,
and either is read as no final word and counted by no breaker, so a deployed
connector keeps working and its texts end `Sent` as before.
A new state rather than a column on `Sent` keeps every predicate that reads
`Status <> 'Pending'` as ended true of the rows that are, and keeps the
reads' claim to the few rows waiting.
**Consequences.** **Every accepted text costs reads**, one a
`pollInterval` until its status ends it, and a provider that reports late
holds a row in the index for up to the give-up age and `readAfterExpiry`.
**A worker from before this record ignores an `Accepted` row**: its claims,
gauges and purge read `Pending` and ended rows alone, so a canary's older
track neither sends a text twice nor reads its status, and ADR-126's hold
on `sms.baseUrl` needs no new commit. But a rollback past this release
leaves its `Accepted` rows unread, and unpurged, until this release runs
again, whose first read past the horizon ends each `Sent`. **`Delivered` is
the provider's word**, which some aggregators give for the carrier's
network and not the handset; the connector decides what it maps to it.
**The second provider is still owed**: a `failed` text now ends
`Undeliverable`, where the fallback will hand it on instead.

**Amended by
[ADR-296](ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)**:
where a second provider is named, a `failed` text is handed to it under the
same id rather than ended, and its reads go to the second from then on.

**Amended by
[ADR-418](ADR-418-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md)**:
the instant a provider is told to drop a price proposal's text is when its answer is due, where that comes before the
give-up age, and the reads end `readAfterExpiry` past it. An erased proposal's text ends `Sent` at its next pass,
unread.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
