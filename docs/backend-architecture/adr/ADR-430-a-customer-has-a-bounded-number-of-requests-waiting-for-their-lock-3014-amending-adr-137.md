# ADR-430 — A customer has a bounded number of requests waiting for their lock (#3014), amending ADR-137

**Decision.** In each replica of Ordering's API, at most `CustomerLockQueue.MaxWaiting` requests of one customer wait
for that customer's lock
([ADR-137](ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md)).
One more is refused before it asks the server for the lock. The answer is a 429 with `Retry-After` and the code
`order.customer_busy`. The request that holds the lock is not counted.

Only a request with a signed-in caller is counted. A consumer and a worker's pass wait as they did.

**Why.** ADR-137 said that no other customer waits. That holds for the lock and not for what a waiting request holds: an
open transaction, and so a connection out of the pool every customer shares. One account sending changes of its cart
side by side stays inside the edge's budget, and could fill the pool for the length of
`PersonalDataErasureRepository.LockWait`. Then everybody's requests failed.

The bound is in `LockSubjectAsync` and not on the routes. Every request that takes the lock goes through it, so a new
endpoint has the bound without anybody remembering to ask for it. A limiter in the API was rejected for that reason, and
a shorter wait because it refuses one honest request behind a slow one and still lets many hold a connection.

The status is 429 and not the lock's 503. The caller's own requests caused it, and a 503 is spent from the availability
budget ([§13.7](../13-observability.md)), which one customer could then use up.

A message is not counted, because an erasure must not fail for as long as its subject keeps the queue full. Consumers
are bounded already, by their endpoint's concurrency.

**Consequences.** The refused request took its connection for a moment, to open its transaction, and gives it back at
once. It took no effect, so the client sends it again.

The count is one replica's, as the pool is. A customer whose requests reach several replicas has as many counts, and in
each pool its waiting requests take no more than one count's worth, beside the one that holds the lock.

A client that sends more changes at once than the bound sees a 429 where it used to wait. It is one that sends a cart's
lines side by side rather than one after another, and each change waits for the one before it in any case.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
