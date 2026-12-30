# Runbook — error queue depth

| | |
|---|---|
| Alert | `ErrorQueueDepth`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any message in any `*_error` queue |
| Signal | `rabbitmq_queue_messages`, from the RabbitMQ exporter — not a solution instrument |
| Owner | The service team that owns the consumer ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

MassTransit retried a message to exhaustion and moved it to the error queue.
**A business process has stopped** — whatever that message was going to cause
has not happened, and nothing will retry it without a human.

The threshold is `> 0` because there is no healthy number of poison messages.

## Which queue, and therefore which consumer

The queue name is the endpoint name plus `_error`, so it names the receive
endpoint directly. §9.8 and §9.4 define them, and **Ordering declares
several**, each with an error queue of its own:

| Endpoint | Carries |
|---|---|
| `ordering-catalog-events` | Catalog's product events → the price projection and its marks, and the name and barcode projections (§6.6) |
| `ordering-product-names` | `ProductRenamed` → the name projection (§6.6) |
| `ordering-product-identifiers` | `ProductIdentifiersChanged` → the barcode projection (§6.6) |
| `ordering-commands` | The seven commands §9.6's saga sends to this service, three of them about a held price ([ADR-420](../backend-architecture/adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)), and the events that raise a review: Payments' `PaymentReportedAfterCancellation`, `PaymentCaptureFailed` and `PaymentRefundFailed`, and Receipts' `ReceiptFailed` |
| `ordering-picking-commands` | `MarkOrderPacked`, `AmendOrder` and `CancelUnfilledOrder` from a picking service, which may be one outside the platform ([ADR-338](../backend-architecture/adr/ADR-338-a-picking-services-commands-have-a-queue-of-their-own-which-an-outside-account-may-be-granted-2755.md)); one left here was not applied, so the order waits unpacked, at its old quantities, or confirmed with nothing to pack |
| `ordering-stock-events` | `StockReserved` → `Order.ConfirmStock` |
| `ordering-fulfilment-saga` | The saga's own correlated events and timeouts |
| `ordering-proposal-timers` | The end of a customer's time to answer a proposed amendment, or to pay for it ([ADR-335](../backend-architecture/adr/ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md), [ADR-379](../backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)); one left here keeps the order from being packed until the proposal is answered, paid for or withdrawn |
| `ordering-supplement-events` | Payments' `SupplementaryPaymentAuthorised` and `SupplementaryPaymentDeclined` → the accepted amendment, applied or closed ([ADR-379](../backend-architecture/adr/ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)); one left here is closed as `unpaid` by its timer, and its money goes back |
| `ordering-stock-moves` | Inventory's `StockMoveFailed` → the line back where it is held ([ADR-381](../backend-architecture/adr/ADR-381-a-line-moves-to-another-location-in-one-amendment-and-goes-back-where-inventory-cannot-hold-it-there-2918.md)); one left here leaves the order naming a location that does not hold its goods, which is where its sale is then reported |
| `ordering-payment-captures` | Payments' `PaymentCaptured` → the order's mark that its money is taken ([ADR-398](../backend-architecture/adr/ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md)); one left here leaves an order amended down and up again judged against money already given back, so replay it before the order is packed |
| `ordering-privacy` | The erasure request and its closing (§11.7) |

**List them from `Endpoints`/`DependencyInjection.cs` rather than from memory.**
An earlier version of this runbook named the first two and stopped, which is
worse than naming none: the tool's `list` below still shows every one, but an
on-call who trusts a short inventory reads a poisoned `ConfirmStock` or a stuck
saga as "no Ordering error queue" and looks in another service.

The alert's `queue` label names the one that fired. Every dead-letter queue and
its depth comes off the Management API through the tool, which runs as
`dead-letter-operator`:

The tool and every `curl` below reach the Management API through one
port-forward; start it first, whichever path you take:

```bash
kubectl -n <ns> port-forward svc/rabbitmq 15672:15672 &
```

```bash
# The tool's own account (ADR-072), read rather than typed so the password
# reaches no history; DEAD_LETTERS_USER defaults to dead-letter-operator.
read -rs -p 'dead-letter-operator password: ' DEAD_LETTERS_PASSWORD; echo
export DEAD_LETTERS_PASSWORD

py -3.14 tools/dead-letters/dead_letters.py list
```

## Read the message before deciding anything

**[`tools/dead-letters`](../../tools/dead-letters/README.md) does this**, and
every step below that moves a message:

```bash
py -3.14 tools/dead-letters/dead_letters.py inspect <endpoint>_error --limit 5
```

It prints the three fields this section asks for, through the same requeueing
`get` the `curl` below makes, and runs as `dead-letter-operator` from the
variable above, whose grant its README argues. The rest of this section is what
it does underneath, and the way in when the tool is not to hand.

**`rabbitmqctl` will not do this.** `list_queues` and `info_all` return queue
metadata and counts — they do not return a message body or a header, which is
everything the steps below need. Use the Management API's `get` with
`ackmode=ack_requeue_true`, which reads the message and puts it back:

**The credentials are not `guest/guest`, and since
[ADR-036](../backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md)
that account exists nowhere.** It was §14.1's Compose default until the broker
gained per-service identities; a deployed broker's credentials are supplied by
External Secrets ([§15.4](../backend-architecture/15-cicd-deployment.md)), one
Secret per service. **A service account will not do either**: this procedure
needs the Management API and the shovel, and a `*-svc` account carries no tags
at all — deliberately, since `administrator` is what made the shared account
worth stealing. Whoever runs this needs an operator credential from the vault,
not a copy of a service's.

**Keep them out of `argv`.** Anything passed as `curl -u` or `-d` is visible in
the process list to every user on the box, and an incident is exactly when a
shell is being shared and scrollback is being pasted into a channel. A
mode-0600 curl config carries the credential, and the request body comes from
stdin:

**And out of the shell's history.** A password typed into a command, or into
a here-document, is saved with it and written to `~/.bash_history` on exit, so
the config is written from a variable that `read -s` fills: paste the vault's
value at the prompt. The two substitutions escape a backslash or a double quote
in it, which curl's config syntax would otherwise read as its own:

```bash
# Through the port-forward started above. Read, never typed into a command:
# neither value reaches the shell's history, and printf is a builtin, so
# neither reaches a process list either.
umask 077
read -r -p 'operator: ' OPERATOR
read -rs -p 'password: ' OPERATOR_PASSWORD; echo
esc=${OPERATOR_PASSWORD//\\/\\\\}; esc=${esc//\"/\\\"}
printf 'user = "%s:%s"\n' "$OPERATOR" "$esc" > "$HOME/.rabbit.curl"
unset esc

curl -sS --config "$HOME/.rabbit.curl" -X POST \
  -H 'content-type: application/json' \
  -d @- http://localhost:15672/api/queues/%2F/<endpoint>_error/get <<'EOF'
{"count":5,"ackmode":"ack_requeue_true","encoding":"auto"}
EOF
```

**This file is the operator's and not the tool's**: never point
`DEAD_LETTERS_CREDENTIALS` at it, or the tool runs as the operator rather than
as `dead-letter-operator`. **Delete it and both variables when the incident
closes** — `rm -f "$HOME/.rabbit.curl"; unset OPERATOR_PASSWORD
DEAD_LETTERS_PASSWORD` — and use a credential you can revoke rather than the
service's own.

`ackmode=ack_requeue_true` is the load-bearing part: **`ack_requeue_false`
consumes the message and it is gone.** The Management UI's *Get messages* with
**Requeue: yes** is the same call behind a form, and is the usual way to do it.

What you want off the result:

- **`MessageId`** — ties to §9.5's inbox, and for an integration event to the
  row of the publisher's `OutboxMessages` that sent it. That row's `TraceParent`
  finds the trace and logs of the request behind it
  ([§9.4](../backend-architecture/09-messaging.md)). A command or timeout the
  saga sent has no row there.
- **`CorrelationId`** — on an integration event, the business id its publisher
  chose, an order's for one, and not the request's
  ([§9.1](../backend-architecture/09-messaging.md)). For a command, read the
  business id from the body.
- **`MT-Fault-Message` / `MT-Fault-StackTrace`** — MassTransit's own headers,
  carrying why the final attempt failed. This is the field that decides
  everything below.

## Replay or discard

### Replay — the message is fine, the world was broken

A dependency that was down, a database that was failing over, a deploy mid-roll.
The payload is valid and the consumer would now succeed.

**Replay with the tool**: a dry run first, which says what would move, then the
same command with `--execute` and a record file:

```bash
py -3.14 tools/dead-letters/dead_letters.py replay <endpoint>_error --all
py -3.14 tools/dead-letters/dead_letters.py replay <endpoint>_error --all \
    --execute --record incident.jsonl --audit-log audit.jsonl
```

`--message-id <id>`, repeatable, replays only those and returns the rest. Each
message keeps its `MessageId`, its headers and its body's bytes, and each move
is an audit line; its README says how, and what a run can lose and where.

**Prefer the tool**: it stores nothing in the broker. Where it cannot run,
**move the messages back with the Management API's shovel**, declared as a
one-shot parameter, which needs an operator credential carrying `policymaker` —
more than `dead-letter-operator` holds. It moves every message on the error
queue back to the endpoint and deletes itself when the queue is empty.

**The shovel connects as a replay identity, never as you.** Its URIs, password
included, are stored in the vhost's shovel parameter, which every `policymaker`
and `administrator` user can read and which `GET /api/definitions` exports into
every backup taken while it exists. So the password in them is one that is
worth nothing once the replay is done: an identity whoever administers the
broker creates for this replay, with read on `ENDPOINT_error`, write on the
`ENDPOINT` exchange, and configure on both in case the shovel declares them,
and deletes when the queue has drained. The shovel publishes to that exchange,
as the tool's replay does, rather than to the queue: a `dest-queue` publishes
through the default exchange, a write on every queue by name that the identity
is not given. The `policymaker` credential stays in the curl
config, for the call that declares the shovel:

**Percent-encode the credential before it goes in the URI.** A generated
password containing `@`, `:`, `/`, `#` or `%` — which a vault-issued one often
is — gets parsed as URI structure rather than as the credential, so the shovel
is created and then fails to connect. During an incident that reads as "the
replay did nothing".

The body carries that URI, so it goes in through stdin for the same reason the
first request did, and never on the command line:

```bash
# Reads from stdin, NOT from argv. An earlier version passed the value as an
# argument, so the encoder written to keep the password off the command line
# put it on the command line of its own child — visible in the process list for
# as long as Python ran.
enc() { py -3.14 -c 'import sys,urllib.parse as u; print(u.quote(sys.stdin.read(), safe=""), end="")'; }
read -r -p 'replay identity: ' REPLAY_USER
read -rs -p 'replay password: ' REPLAY_PASSWORD; echo
user=$(printf '%s' "$REPLAY_USER" | enc); secret=$(printf '%s' "$REPLAY_PASSWORD" | enc)
unset REPLAY_PASSWORD
uri="amqp://$user:$secret@localhost:5672/%2F"

# An encoder that failed prints nothing, and a URI without its credential is
# accepted and then fails silently, below. Stop here instead.
[ -n "$user" ] && [ -n "$secret" ] || echo 'the encoder failed: do not run the PUT' >&2

# Unquoted heredoc, so $uri expands. Everything else here is literal.
[ -n "$user" ] && [ -n "$secret" ] && curl -sS --config "$HOME/.rabbit.curl" -X PUT \
  -H 'content-type: application/json' \
  -d @- http://localhost:15672/api/parameters/shovel/%2F/replay-ENDPOINT <<EOF
{"value":{
  "src-protocol":"amqp091","src-uri":"$uri","src-queue":"ENDPOINT_error",
  "dest-protocol":"amqp091","dest-uri":"$uri","dest-exchange":"ENDPOINT",
  "src-delete-after":"queue-length","ack-mode":"on-confirm"}}
EOF

# Watch it drain, then confirm the shovel removed itself.
curl -sS --config "$HOME/.rabbit.curl" http://localhost:15672/api/shovels/%2F
```

**Both URIs are spelled out, and a bare `amqp://` is the trap.** The shovel runs
*inside* the broker and connects with its own credentials, so an unqualified URI
means `guest` — which on a deployed broker is not a user. The API accepts the
parameter and the shovel then fails to connect at both ends, which is a worse
outcome than a rejected request because it looks like it worked. Both failure
modes present identically, and both are silent.

**The shovel definition persists with the replay identity's password in it**
until it deletes itself or you remove it.
`DELETE /api/parameters/shovel/%2F/replay-<endpoint>` if it is still there
after the queue drains, then have the identity deleted, which is what makes a
copy of the parameter in a backup worth nothing.

`src-delete-after: queue-length` is what makes this one-shot: the shovel stops
after the messages present when it started, so a consumer that fails again does
not get replayed in a loop. `ack-mode: on-confirm` is what makes it safe — a
message is removed from the error queue only once the destination has confirmed
it.

**Requires the `rabbitmq_shovel` and `rabbitmq_shovel_management` plugins.**
§14.1's image now enables both — it was the delayed exchange alone until this
procedure needed them, because a replay path the shipped image cannot run is
not a replay path. A deployed broker is somebody else's image, so check anyway:
the shovel management plugin serves this path, so a 404 here means it is
absent.

```bash
curl -sS -o /dev/null -w '%{http_code}\n' --config "$HOME/.rabbit.curl" \
  http://localhost:15672/api/shovels/%2F
```

If they are absent, **stop and ask whoever administers the broker to enable
them**, or use the tool, which needs no plugin, rather than improvising.
Enabling a plugin is `rabbitmq-plugins` on the node: `pods/exec` on the broker
and its Erlang cookie, which is full control of the node with no broker account
behind it, so it is break-glass for the broker's owner and not an on-call step.
Both plugins ship inside the official image, so enabling them needs no download
and no restart — which is why it is a recovery here rather than a hand-rolled
consume-and-republish loop. That loop is where messages get lost at 03:00: it
has to reproduce the headers `MT-Fault-*` and `MessageId` exactly, and a mistake
consumes the evidence. `tools/dead-letters` is that loop written once: it writes
each message to the record file before it publishes it, and its suite pins the
id, the headers and the bytes.

**Replay is safe by design and it is worth knowing why.** §9.5's inbox filter
records `MessageId` and makes a second delivery of the same message a no-op
inside the handler's own transaction — so replaying something that partly
succeeded does not double it. That guarantee is per consumer, so it holds for
the endpoint this message came from and says nothing about side effects a
handler produced outside the database.

### Discard — the message can never succeed

A contract the consumer no longer understands, a payload that was malformed at
source, or an event whose effect has since been produced another way.

Purge only after recording the message body somewhere durable. Once it is gone
the only record is whatever you saved. **The tool's discard does both**, and
refuses to run without the record file:

```bash
py -3.14 tools/dead-letters/dead_letters.py discard <endpoint>_error --message-id <id> \
    --execute --record incident.jsonl --audit-log audit.jsonl
```

To empty the whole queue without it, through the Management API as your own
broker account, so the purge is tied to one:

```bash
curl -sS --config "$HOME/.rabbit.curl" -X DELETE \
  http://localhost:15672/api/queues/%2F/<endpoint>_error/contents
```

Not `rabbitmqctl purge_queue` through `kubectl exec`: that authenticates with
the node's Erlang cookie, so it needs `pods/exec` on the broker, passes no
permission check and is tied to no account.

**A purge takes the whole queue, and the shovel above takes the whole queue
too.** Neither filters, so on a **mixed** queue there is no order of the
two that is safe: shovel first and the unreplayable messages go back to a
consumer that will refuse them again; purge first and the replayable ones are
gone.

**So do not purge a mixed queue.** Empty it one way or the other instead:

1. **Replay everything**, then work whatever returns to the error queue as a
   smaller, uniform problem. Poison messages simply come back, which costs a
   round trip and loses nothing. The tool's `--all` reads the queue's whole
   depth, up to 1000 messages a run, and says `truncated` and exits 1 if it left
   some: run it again until it does not.
2. Or **move the unreplayable ones out first** — the tool's `discard` with a
   `--message-id` for each takes exactly those among the first `--limit`
   messages, so set `--limit` to at least the queue's depth, 1000 at most, past
   which a message is out of its reach until those ahead have gone; it records each
   before it goes and returns the rest. By hand, `get`
   with `ackmode=ack_requeue_false` consumes exactly the messages it returns,
   so with `count` set to the number you have identified and confirmed at the
   head of the queue, that is a selective removal. Record each body before it
   goes.

The first is almost always right. Reach for the second only when replaying
would cause a side effect the inbox filter does not cover — §9.5 makes
redelivery of the same `MessageId` a no-op *inside* the handler's transaction,
and says nothing about what a handler did outside the database.

### Escalate — the message is fine and so is the consumer

**Some arrivals here are neither a bug nor a broken dependency.** §9.6's saga
faults deliberately on `PaymentAuthorised`, and on an `OrderCancelled` this
service cannot account for
([#124](https://github.com/alexander-shamray/blueprint-backend/issues/124),
[#123](https://github.com/alexander-shamray/blueprint-backend/issues/123)),
rather than letting MassTransit's default consume either silently — because
the alternative is money moving, or a customer's cancellation vanishing, with
nothing raised anywhere.

**Recognise them by the same two things, because they were built to read
alike.** The queue is `ordering-fulfilment-saga_error`, and `MT-Fault-Message`
names a saga instance that could not be found rather than an exception thrown
inside a transition: the cancellation branch raises the same `SagaException`
`Fault()` raises, deliberately, so one recognition covers both. **The message
type then selects the procedure**, and it is in the body's `messageType` rather
than in a header — [`skipped-queue.md`](skipped-queue.md) says where.

#### `PaymentAuthorised` — money moved on an order nothing is tracking

Payments authorised a card for an order whose fulfilment saga had already
finished, normally one this platform cancelled. Replaying it can never work.
Then:

1. **Do not replay.** The instance is deleted and will not come back, so a
   replay faults again on the same message. This is the one case in this
   runbook where replay is wrong even though the message is well formed.
2. **Take the order id from the message and follow
   [`order-review.md`](order-review.md)'s
   `payment_authorised_during_compensation` procedure**, which is written for
   exactly this money question. The row it expects may not exist — that is the
   point of this arrival: the saga was gone before it could raise one, so the
   error-queue message is standing in for the row.
3. **Discard with a record once the money is resolved**, on the terms below.

**One whose fault names a state instead, `AwaitingPrice`, is another case.** The
instance is there, waiting for a new price, and Payments had said that the
payment was ended with nothing held. An authorisation after that contradicts it.
Do not replay it: by then the order may be waiting for its next payment, which
the replay would confirm at the wrong amount. Read the order's rows in
`payments.PaymentIntents` and the provider's record of each. Money held or taken
for the ended attempt, whose `DeclineReason` is `repriced`, goes back by
[`order-review.md`](order-review.md)'s `payment_after_cancellation` procedure,
and the fault itself is a defect to file
([ADR-428](../backend-architecture/adr/ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)).

> **A run of these is a different signal from one of them.** A single arrival
> is an interleaving §9.6 bounds but cannot prevent. Several for the same
> period means Payments is answering later than the fifteen minutes the saga
> still waits once it has given an order up, which is a conversation with Payments about latency rather
> than an incident in Ordering.

#### `OrderCancelled` — a cancellation with no workflow to stop

Something cancelled the order and no saga instance existed to hear it. Only
two arrivals are discarded: an `Origin` of `workflow`, which is the saga's echo
or a picking service's `CancelUnfilledOrder` for an order that already has its
row in `ordering.OrderReviews`
([ADR-394](../backend-architecture/adr/ADR-394-a-picking-service-ends-an-order-nothing-of-which-was-found-as-out-of-stock-3053-amending-adr-319-and-adr-338.md)),
and an absent `Origin`, which is a
rolling deploy publishing from before the field existed. **Everything else
faults, so `user` is the EXPECTED value here rather than the only possible
one** — the branch is an allow-list, and a blank, a malformed field or a
vocabulary member some future release starts sending reaches this queue
exactly as a customer's cancellation does.

**So read `Origin` first, and branch on it before anything else.** A value
of `user` is a real cancellation and the two procedures below are for it.
**Anything else is a contract failure rather than an order to recover**:
some producer is sending an origin this build does not know, which is a
deployment problem (§9.2, ADR-026) and not something replaying the message
fixes. Find the producer, record the value, and take it to whoever owns that
release; do not run the recovery below on it, because it assumes a customer
asked and that is the one thing an unknown origin does not establish.

> **The suite says this can happen rather than the prose merely allowing
> it.**
> `A_cancellation_carrying_an_unknown_origin_faults_rather_than_being_discarded`
> publishes `operations_console` and asserts the fault, which is what an
> allow-list is worth having for — and what makes "everything here is a user
> cancellation" a claim this page cannot make.

For a `user` origin there are two ways to get here, and they want opposite
things.

**Read `Origin` and the order id off the body, then ask whether the saga ever
existed.** [`stuck-saga.md`](stuck-saga.md)'s first query answers it for a live
instance; its outbox query answers the rest, by showing whether this order's
`OrderPlaced` was ever dispatched.

1. **The cancellation overtook its own `OrderPlaced`.** §9.4 orders nothing
   between two of Ordering's own outbox rows, so a cancellation can reach the
   saga's queue before the placement that creates the instance. §9.8's retry
   envelope — about seventy seconds — normally covers that gap, which is why
   the arrival faults rather than being discarded: the retries are what give
   the placement time to land. **Reaching this queue means it did not land
   inside that envelope**, so find the `OrderPlaced` row before deciding
   anything.
   - **The `OrderPlaced` row is unsent or failing** — an outbox fault, and
     [`outbox-broker.md`](outbox-broker.md) is the procedure. Fix it, let the
     placement create the instance, and **then replay this message**: it
     correlates, compensates, and releases whatever was reserved. This is the
     one faulted arrival on this page replay can fix, and the order matters —
     replayed before the placement lands, it faults again.
   - **The `OrderPlaced` row is there and `ProcessedAt` is set, and still no
     saga exists.** The dispatcher published it and the saga never consumed
     it, which is a delivery fault rather than an outbox one: the binding or
     the consumer was absent when it arrived, so the placement went to
     `ordering-fulfilment-saga_skipped` with nothing to correlate it to.
     [`skipped-queue.md`](skipped-queue.md) is the procedure. **Restore the
     placement first and this message second** — the same ordering the
     branch above needs, for the same reason.

     > **This branch was missing and the tree read as though it were
     > complete.** `ProcessedAt` proves publication and nothing about
     > consumption, which the bullet below already says — so a placement that
     > was published, skipped, and never consumed fitted neither "unsent or
     > failing" nor "no row at all", and an operator following the tree would
     > have fallen through to the discard. **A decision tree with no branch
     > for a reachable state is worse than one that admits it stops**, because
     > the reader takes the nearest branch rather than stopping.

   - **There is no `OrderPlaced` row at all** — and **this does not mean the
     placement was never published.** §9.4's retention purge deletes
     *processed* outbox rows after seven days
     (`RetentionPolicy.OutboxWindow`), while a message sits in the error
     queue until somebody handles it — so on an order older than that window
     the absence is the purge rather than the evidence. `ProcessedAt` would
     not settle it either: it records that the dispatcher published the row,
     not that the saga consumed it.

     **So establish what happened downstream before discarding anything.**
     Read the order's own age and status, look for an
     `ordering.OrderReviews` row, and ask Inventory and Payments whether
     this order id ever reached them. Only where the order is inside the
     retention window, has no review row and neither service has heard of
     it is "nothing downstream ever heard of this order" a conclusion:
     confirm the order reads `Cancelled`, record the message, and discard
     it. Otherwise treat it as case 2 below — a cancellation with real
     downstream work behind it, which is a person's to reconcile.

     > **This bullet said the absence proved it, and that was an
     > instruction to destroy a real cancellation.** Stock reserved and a
     > card authorised eight days ago leave no outbox row and every other
     > trace; discarding on the strength of the missing one loses the only
     > record that the customer asked. **An absence is evidence only where
     > something guarantees the thing would still be there**, and a
     > retention window is precisely the guarantee this repository does not
     > have.
2. **The saga had already finalised, down a branch that escalated.** A
   `not_confirmed` or `not_despatched` timeout finalises the instance and
   leaves the order live, so a customer cancelling afterwards has nothing to
   correlate to; so does a despatch reaching an instance that had already
   observed the cancellation, which finalises on the `MarkOrderShipped` and
   raises `cancelled_after_confirmation` on the way out. **Do not replay** —
   the instance is gone and will not come back. The order is already in front
   of a person: find its row in `ordering.OrderReviews` and take the
   cancellation to whoever is working it
   ([`order-review.md`](order-review.md)), because "the customer has since
   cancelled" changes what that person should do — a `not_despatched` review
   becomes a despatch to stop rather than one to expedite, with the money
   Payments' to void or refund off that cancellation and the review's to
   confirm. Discard with a record once it has been passed on.

> **A run of these says placements are not reaching the saga at all.** One is
> an interleaving §9.6 bounds but cannot prevent. Several for the same period
> mean `OrderPlaced` is not reaching `ordering-fulfilment-saga` at all — an
> outbox that stopped, or a binding lost in a rollout — and the cancellations
> are only the visible half of it, because a placement that never arrives is
> silent. Check that endpoint's depth and
> [`outbox-broker.md`](outbox-broker.md) before working them one at a time.

### Fix first — the consumer has a bug

Then neither replay nor discard is right yet. Leave the messages parked, ship
the fix, and replay afterwards. Messages in an error queue are not lost and are
not costing anything; replaying into a consumer that still throws just fills the
queue again and burns the trail.

## Why it reached the error queue at all

Worth answering before closing, because the retry policy is the thing that
failed. §9.8's endpoint configuration sets retry, then the inbox filter, then
an outbox, in that order — **and which outbox depends on the endpoint**.
Ordering's ordinary endpoints take the in-memory one, which defers sends until
the consumer returns; `ordering-fulfilment-saga` takes MassTransit's
transactional outbox instead
([ADR-032](../backend-architecture/adr/ADR-032-the-sagas-outbox-is-masstransits-in-the-sagas-own-transaction.md)),
which writes them to `ordering.OutboxMessage` in the saga instance's own
transaction. The **order** is the same on every one and the nesting rule behind
it is unchanged; what differs is what a failure after the commit costs, and on
the saga's endpoint it now costs a redelivery rather than the messages.
If a transient fault exhausted the retries,
the policy may be too tight for that dependency. If a *deterministic* fault
consumed every attempt, retrying it at all was wasted — a poison message should
fail fast, and MassTransit's `Ignore<T>` for known-terminal exception types is
the lever.

**The missing-instance arrivals above are the case where that answer is "it was
supposed to".** Nothing failed: §9.6 chose the error queue as the destination
because it is the only channel that reaches a human.

**What the retries in front of them are worth differs by arrival, and reading
them as waste in both directions is the mistake.** For `PaymentAuthorised` they
are known to be wasted — a deleted saga instance does not return — and are
accepted rather than filtered because excluding them means naming a MassTransit
exception type in `ordering-fulfilment-saga`'s retry policy, and a minute of
backoff on an arrival this rare is cheaper than one endpoint's ladder differing
from every other endpoint's. For an `OrderCancelled` racing its own
`OrderPlaced` they are the mechanism rather than the cost: about seventy
seconds is what the placement still in flight has to land in, and a message
that reaches this queue has already spent it.

## Closing it

The alert clears when the queue is empty. Confirm the messages **went
somewhere** — replayed and processed, or discarded with a record — rather than
having been purged to clear the graph. An empty error queue and a green
dashboard look identical whichever way it happened, which is the same trap
[`outbox-abandoned.md`](outbox-abandoned.md) opens with.
