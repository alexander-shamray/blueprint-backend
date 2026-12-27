# Runbook — an erasure request a holder has not answered

| | |
|---|---|
| Alert | `ErasureRequestsOverdue`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any unclosed `ErasureRequest` past its due time, whether or not `OverdueSweepService` has marked it `Overdue` |
| Signal | `privacy.erasure.overdue` and `privacy.erasure.overdue.missing` by `responder`, `ErasureMetrics` in `src/Services/Privacy/Privacy.Infrastructure/Observability` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Privacy ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Staff or the customer raised an erasure request, every holder in the responder
set the request stored was asked to delete the subject's personal data, and at
least one has not said it did within `Privacy:CompletionSlo`
([ADR-092](../backend-architecture/adr/ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)).
Silence is the one outcome a choreography cannot tell from success, which is
what this alert exists for. **The subject's data may still be held** by every
holder named in `privacy.erasure.overdue.missing`; the others have answered.

Nothing closes an overdue request by itself and nothing is lost by waiting:
the request keeps the subject's id, because a reissue needs it, and a holder
that answers late is still counted. A ticket, not a page, for that reason; the
service level is the statutory clock, and the adopter's reading of it is
`privacy.completionSlo` in `deploy/helm/privacy/values.yaml`.

## What is *not* affected

- **Holders that are counted.** Their audit rows carry the hash of the
  request and the subject, and their data is gone, but for what a worker's
  holder said it keeps until its `retainedUntil`.
- **Any other request.** Each request is its own row and its own count.
- **Other alerts.** A request parked in a holder's error queue raises
  `error-queue.md`'s own alert as well as this one.

## Find the cause

Which holder is silent, and what has Privacy seen of it. `$STAFF_TOKEN` is a
`commerce-api` token holding `privacy:erase`; on a local stack it is the
`privacy` login's, taken as `deploy/compose/README.md` shows. `$GATEWAY` is
the gateway's base address and `$REQUEST_ID` the overdue request's
`RequestId`, which the first database query below lists:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -H @- \
    "$GATEWAY/api/v1/privacy/erasure-requests/$REQUEST_ID"
```

The view lists the status, the kind of subject, `missing` (the holders with no
answer that counts), and each answer with its count; it never shows the subject.
The same from the database:

```sql
SELECT r.RequestId, r.Status, r.RaisedAt, r.DueAt, r.Reissues, r.RespondersCsv
FROM privacy.ErasureRequests r
WHERE r.Status = 'Overdue'
    OR (r.Status = 'Open' AND r.DueAt <= SYSDATETIMEOFFSET())
ORDER BY r.DueAt;

SELECT RequestId, Responder, Counted, Count, ReceivedAt, RetainedUntil
FROM privacy.ErasureCompletions
WHERE RequestId = @RequestId;
```

A request the first query lists as `Open` is as late as an `Overdue` one and is
fixed the same way; the sweep has only not marked it. If it stays `Open` for
more than a few minutes, `overdue-sweep` is switched off
([ADR-113](../backend-architecture/adr/ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md))
or failing, which Privacy's log shows; the reissue does not wait for either.

A row with `Counted = 0` whose name is in the set is a holder that did answer,
and keeps a record past what the request admits: see
[*When a holder keeps a record too long*](#when-a-holder-keeps-a-record-too-long).
Any other is a name outside the request's set, recorded and
flagged and never standing in for a holder: a name in the set that the holder
does not answer under fails as silence, and it is the same alert.

Then ask why the holder did not answer, in this order:

1. **The request never reached it.** Its queue, named `<holder>-privacy` as
   in `ordering-privacy` and `bff-privacy`, shows the delivery; a request
   parked in `_error` or `_skipped` is `error-queue.md` or `skipped-queue.md`.
2. **It ran and its answer was lost.** A holder sends
   `PersonalDataDeleteCompleted` to `privacy-completions` after its unit
   commits, so a crash between the two is silence (ADR-094). The holder's own
   audit table holds a row for the request id's hash if it ran: the table is
   `PersonalDataErasures` in the holder's own schema.
3. **Privacy cannot read it.** A completion the broker refuses to deliver, or
   one that fails mapping, is in `privacy-completions_error`.

**A holder that is not one of the platform's services** is an adopter's own
([ADR-273](../backend-architecture/adr/ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md)),
and its audit record is wherever its team keeps it. If `<holder>-privacy` does
not exist, the holder was never deployed or its queue was deleted, and the
broker holds no copy for it: have it deployed, then reissue. If the holder has
been retired, the set is wrong, as below.

## Fix it

Reissue the request, which asks the holders again under the same request id
and a fresh message id and resets the clock. Every consumer is idempotent on
the request, so a holder that already answered answers again with the count
its audit row kept, and Privacy keeps the larger count:

```bash
COMMAND_ID=$(uuidgen)
```

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -X POST -H @- -H "Content-Type: application/json" \
    -d "{\"commandId\": \"$COMMAND_ID\"}" \
    "$GATEWAY/api/v1/privacy/erasure-requests/$REQUEST_ID/reissue"
```

The same command id is the same reissue, so a retry broadcasts once: mint the
id once, keep it, and rerun only the `curl` after a lost reply. A closed
request answers 422: it has let the subject go and cannot be asked again.

A reissue does not change the set, which a configuration change never moves
and only an amendment does (below), and a new request cannot replace an
unclosed one: a raise for the same subject and kind
returns the unclosed request unchanged and publishes nothing. A holder missing
from the set is not waited for: its answer, if it sends one, is recorded with
`Counted = 0` and never stands in for a holder, so the request can close
without it. A name in the set that no holder answers under, a misspelling of
one, never answers, and its holder's answer is the `Counted = 0` row above.

### When the set itself is wrong

Amend that request's set
([ADR-136](../backend-architecture/adr/ADR-136-an-operator-may-amend-an-unclosed-erasure-requests-responder-set-recorded-with-who-when-and-why-1177-amending-adr-092.md)).
Name what to add and what to remove, and say why; the request records your id,
the reason and the time for as long as it is kept. The reason outlives the
subject's id, so it names holders and never the subject. A new amendment takes
a new id, minted once and kept for its retries as the reissue's is:

```bash
AMEND_ID=$(uuidgen)
```

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -X POST -H @- -H "Content-Type: application/json" \
    -d "{\"commandId\": \"$AMEND_ID\", \"add\": [\"shipping\"], \"remove\": [\"shiping\"], \"reason\": \"privacy.responders misspelt shipping\"}" \
    "$GATEWAY/api/v1/privacy/erasure-requests/$REQUEST_ID/responders"
```

Answers already heard are counted again against the new set, so the
`Counted = 0` row of a holder you add now counts, unless it keeps a record too
long, as below. If nothing is left missing the request closes there and then,
which the view's `status` shows; otherwise reissue it as above, so a holder you
added is asked. That is a new reissue, so mint a new `COMMAND_ID` for it first:
the earlier id replays the earlier reissue and asks nobody. A closed request
answers 422 with `erasure_request.closed`, as a reissue does; a change the set
cannot take answers 422 with `erasure_request.amendment_refused` and says why: a
name already in the set, one not in it, or a set that would be left empty. A
malformed name or a missing reason is a 400.

**Removing a holder asserts that it holds nothing for this subject**, and the
request can close on that assertion alone. Check the holder's own
audit record first, as in *Find the cause*, and remove a name only
when no holder answers under it or the holder never held this subject.

Then fix the configured set, so the next request is raised under the right one:
`privacy.responders` in the deployment's values for a customer's holders, and
`privacy.workerResponders` for a worker's.

### When a holder keeps a record too long

A worker's holder may keep past the request what employment law has it keep, and
says until when
([ADR-276](../backend-architecture/adr/ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)).
Its answer is in the view with `counted: false` and a `retainedUntil` later than
the request's `mayRetainUntil`, which is null where the request admits no record
at all, as one about a customer never does. It has erased the rest.

- **The date is wrong.** Have the holder corrected, then reissue. Its next
  answer replaces this one.
- **The date is right and the limit was too short.** Once whoever reads the law
  for the deployment accepts the date, correct `privacy.workerRetentionLimit`
  and, when every replica runs with it, reissue. The reissue takes the longer
  limit to this request, and the holder's next answer is counted. Do not remove
  the holder: that asserts it holds nothing.

The count falls as the requests close, and the alert resolves.
