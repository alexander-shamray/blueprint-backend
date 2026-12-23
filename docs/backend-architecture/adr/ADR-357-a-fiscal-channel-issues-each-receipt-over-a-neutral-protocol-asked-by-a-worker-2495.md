# ADR-357 — A fiscal channel issues each receipt that is due, over a neutral protocol and asked by a worker (#2495), amending ADR-354

**Decision.** `ReceiptIssuer`, a worker in Receipts' API host, takes each
`Pending` receipt and asks a **fiscal channel** to issue it. The channel is an
adopter's connector in front of a fiscal operator, or the simulator in this
repository, and it serves the neutral receipt protocol, version 1, whose
document is
[`docs/protocols/receipt-v1.yaml`](../../protocols/receipt-v1.yaml): one route,
`POST /v1/receipts`, under the key `receipt:{ReceiptId}`. Three things end a
receipt, each for good:

| State | When | Told to |
|---|---|---|
| `Issued` | the channel answered `201` with a fiscal reference | `ReceiptIssued` |
| `Refused` | it answered `422` with a reason | `ReceiptFailed`, `refused` |
| `Abandoned` | a try failed after `Fiscal:GiveUpAge` had passed since the first | `ReceiptFailed`, `abandoned` |

Anything else is asked again under the same key, at
[§9.4](../09-messaging.md)'s growing intervals. A `202` is one of those: the
operator has not issued the receipt yet, and the repeat is how it is read.
Ordering consumes `ReceiptFailed` on its commands queue and flags the order
for review as `receipt_failed`, by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)'s
precedent.

**What is stated.** A sale's receipt states the order as it was packed, without
the lines of which nothing was, and what each payment paid of it, less a refund
[ADR-354](ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)
counts inside the sale. A refund's receipt names its sale's, so the worker does
not take it until that one is `Issued`. It states the lines only where it gives
the whole total back. A smaller refund goes by amount, because no event says
which lines it is for; a channel that cannot issue such a one refuses it. The
customer's id, name, contact and address are never sent, since this service has
none.

**One channel a deployment.** `Fiscal:BaseUrl`, `Fiscal:ApiKey`,
`Fiscal:SellerName` and `Fiscal:SellerTaxId` are each required and have no
default, and the host does not start without them. The address is `https`
outside Development.

**Why.** The channel is slow, is a third party's and is down sometimes, and
nobody waits on a receipt. So the call is a worker's, outside any transaction
([§6.3](../06-cqrs.md)), and not a consumer's, whose retries end in minutes. The
row is claimed under a lease, in the outbox dispatcher's shape, and its outcome
is written only by the pass that still holds the lease. A crash between the two
repeats the call, and the key makes the repeat the same receipt.

The age is counted from the first try, and only a try that failed spends it. If
it ran from the day a receipt fell due, a worker stopped for longer than the age
would give up, on its return, every receipt it had never asked for.

The receipt stays an entity that its order's record ends, so the outcome and
its event are one aggregate's and one transaction's
([§6.3](../06-cqrs.md)). The lease, the attempts, the first try and the trace the
receipt fell due in are columns no domain type has.

**Where this departs from
[the design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md).**
Its section 6.3 gives a deployment several named channels and a map from each
payment channel to one, and sends how each payment was made. Payments'
contracts do not name their channel yet, so nothing could choose; the map and
the member come with that name, as additions. Its section 6.4 has a channel
state what it can do and be read by reference. Nothing here would call either:
a kind it cannot issue is a `422`, and a repeat of the key is the read.

**Consequences.** A receipt that failed is a person's. Nothing here asks again
for one that has ended, and the review's runbook says what they do. Until
somebody settles a sale's, the refunds of that order wait `Pending`, and
nothing tells anyone of them.

A fiscal reference, and what a customer verifies a receipt with, stay in this
service's table. Neither event carries them, as a broker's logs and error queues
are read by more people than that table is. A reader that needs one asks for it,
and the customer's read is still #2495's to build.

There is no conformance suite, so a connector is held to the document by nobody
here. No chart renders the four keys, as Receipts has no chart, and that is the
exception [§15.3](../15-cicd-deployment.md) has a record name. The chart it gets
has to render them, with the key from a Secret and an egress rule for the
channel. `receipts.fiscal.duration` and `receipts.ended` count the calls and
the endings, and no alert reads them yet. A refused receipt does reach a person,
by the review.

The migration gives the rows that exist no payments. That is harmless only
because no environment runs the service (ADR-354).

**Amended by
[ADR-361](ADR-361-a-capture-and-a-refund-name-their-channel-and-a-refund-may-name-its-orders-lines-2495.md)**:
Payments' contracts now name their channel, and an event may say which lines a
refund is for. Receipts keeps neither yet, so a smaller refund still goes by
amount and a deployment still has one fiscal channel.

**Amended by
[ADR-363](ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)**:
Receipts keeps both. A deployment may have several fiscal channels, a refund of
less states the lines it names, and Receipts refuses two kinds of receipt
itself.

**Amended by [ADR-366](ADR-366-a-customer-reads-their-orders-receipts-whose-customer-comes-on-the-packing-and-receipts-is-a-sixth-holder-2495.md)**:
the customer's read exists, `OrderPacked` gives this service the customer's id,
which no fiscal channel is sent, and Notifications and the BFF consume
`ReceiptIssued`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
