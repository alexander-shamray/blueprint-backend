# ADR-219 — An idempotency claim is leased briefly and its outcome kept for the claim's window (#2212), amending ADR-038

**Decision.** [§8.5](../08-caching-redis.md)'s `IdempotencyBehavior` claims a
key for `IdempotencyRetention.ClaimLease`, two minutes, and no longer for
`IdempotencyRetention.Window`. A claim that nobody completes or releases frees
its key when the lease ends, whatever stopped the claimant. A completed entry
still lives `Window` from its claim: `IIdempotencyStore.CompleteAsync` takes
`afterLease`, the behaviour passes `Window - ClaimLease`, and the Redis store
sets the entry's expiry to what the lease had left plus that, read and written
in the script that already compares the token, so both terms are Redis's clock.
Tests hold the lease above twice `ServiceOptions.OperationTimeout`, §9.7's
request deadline, and below `Window`. This amends
[ADR-038](ADR-038-the-marker-and-its-claim-are-ordered-by-construction-not-a-margin.md),
whose consequence that `CompleteAsync` takes no duration it replaces; its
decision, that the window starts at the claim and before the marker's stamp,
stands and is what the extension is shaped to keep.
**Why.** One time to live for both states made a dead claimant's key unusable
for up to a day. Only the claiming process ends a claim early, by `ReleaseAsync`
or `CompleteAsync`, so a pod killed by a rollout, an out-of-memory kill or a
lost node between the claim and the completion left the key `in-progress`, and
every retry of that `CommandId` was answered 409 `request.in_progress`, told to
retry, until the key expired. That needs no Redis fault and no exception, and a
rollout that catches a keyed command in flight produces it. The long hold
protected nothing: [ADR-037](ADR-037-the-idempotency-marker-is-a-row-in-the-commands-own-transaction.md)'s
marker is what refuses a second commit, so a retry after the lease either runs
work that never committed or meets the marker and is refused with
`CommandAlreadyCommittedException`: the answer §8.5 already gave after a
day, reached in minutes. The completion could not keep `KEEPTTL`, which would
leave an outcome only the lease's remainder, and could not re-arm a `Window`,
which would start the window at the commit and restore the lag ADR-038
removed.
Adding a fixed extension to what the lease has left is the one shape that
keeps the start at the claim without storing the claim's instant. Keeping one
lifetime and recording the dead claimant in §8.5's release table, the issue's
other answer, was rejected: it documents a day-long refusal on every rollout
in exchange for a protection the marker already gives.
**Consequences.** A handler that outruns its lease now meets a successor in
minutes rather than a day. Both attempts run; the one that commits second
fails at the marker's primary key and rolls back, so nothing commits twice,
and the claim token keeps the loser's write from corrupting the winner's entry
(#127), but that caller gets a failure rather than a replay. A handler that
outruns its lease records no outcome even with no successor, since its token
no longer owns the key, so the next retry is refused as already committed. The
lease is sized against that for the commands that claim today, every one
dispatched from an endpoint
([ADR-061](ADR-061-a-keyed-write-endpoint-is-keyed-by-one-command.md)): only a
handler still running well past the deadline that cancelled its request
reaches it. A command dispatched from a consumer runs under no such deadline,
so keying one is a change that must bound its handler against the lease
first. A longer lease would buy fewer overlaps at the price of a longer hold on
a dead claimant's key — two minutes is a judgement, not a derivation. §8.5's
two hold cases, a `CompleteAsync` that throws and a `TryClaimAsync` that throws
after its `SET NX` landed, shrink from `Window` to the lease. The replay window
is unchanged for a command that completes inside its lease, and so is
[ADR-039](ADR-039-the-markers-purge-asks-the-claim-rather-than-out-counting-it.md)'s
purge: a claim that lapses over committed work is unheld after the lease, but
its marker is selected only once its own window has passed, so *at most one
commit per key while the marker survives* still holds. ADR-039's consequences
about how long a claim holds its key move with it: the overrun it places past
`Window` now arrives past the lease; a held oldest key stops a pass of one for
at most a lease when it is a claim in flight, and a day only when it is a
completed entry; and at the floor a marker becomes deletable when its
completed entry expires, while one whose claim lapsed uncompleted waits out its
own window, since a claim's own length is now a lease the floor refuses. Every
implementation of the port takes the new parameter, and a test double that
ignores it tests nothing about the lifetime, which the Redis store's own suite
does.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
