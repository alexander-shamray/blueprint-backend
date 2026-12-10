# ADR-075 — A product's events are stamped in the order its writes committed

**Decision.** `Product` keeps `LastEventAt`, the stamp of the newest event it
raised, and stamps each later one at the time it is given or, where that is
no later, one tick after `LastEventAt`. `ProductPublished` sets it,
`PriceChanged` and `ProductDiscontinued` advance it, and `WithdrawnAt` is the
withdrawal's stamp. The row version already serialises a product's commits
([§7.3](../07-persistence.md)), so a product's stamps follow the order
its writes committed in, whichever replica's clock each read. The migration
gives an existing row its withdrawal or else its publication, because a
price change left no column behind. The column defaults to the database's
time, because the release still running beside this one inserts without it
([§7.4](../07-persistence.md)).

**Why.** Ordering's price projection orders a product's events by
`OccurredAt` alone ([§6.6](../06-cqrs.md)). Stamped from each replica's own
clock, a price committed on a replica running ahead could carry a later
stamp than a withdrawal committed after it, and the withdrawal's watermark
then did not cover the price row: a withdrawn product stayed orderable, the
residual ADR-074's *Why* names. The same skew inverted two prices, so the
older amount won. Stamping in commit order closes both at the publisher,
which is the only place that knows the order. The per-product sequence §6.6
proposed instead was a fourth field in §9.1's envelope for every service, a
versioning decision under §9.2 and a counter of its own; the stamp is one
column on one table and a contract that does not move. Persisting only the
last price's stamp for `Withdraw` to clear was rejected, because it closes
the withdrawal pair and leaves the two-price inversion open.

**Consequences.** A product's stamp can run ahead of the wall clock by the
skew between two replicas, plus a tick for each event the product raises
before the slower clock catches up: it moves a tick past the last one only
where the clock has not. Two prices for one product no longer share a
stamp, so a tie the projection's strict comparison refuses is only a
redelivery, which ties with itself. The order holds once every replica runs this
release. Until then, during a canary
([ADR-022](ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md))
or after a rollback, the previous release changes prices without advancing
`LastEventAt`, so a price or a withdrawal within one skew of such a change
can still be stamped before it: the residual this record closes, narrowed to
that window and named rather than guarded. The seeder writes `LastEventAt`
beside `PublishedAt`, since it inserts rows in SQL rather than through
`Product.Publish`. An
operator who sets a column in SQL, as ADR-074's consequences allow for a
seller, leaves `LastEventAt` alone, and nothing is wrong with that. Events
from Ordering's own lifecycle and from every other service still carry their
own clock's stamp; this record is about Catalog's three product events.

**Amended by
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)**:
`ProductIdentifiersChanged` advances `LastEventAt` as well, so "Catalog's three
product events" above reads as four.

**Amended by
[ADR-291](ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)**:
`ProductSuspended` and `ProductResumed` advance `LastEventAt` as well, once
Catalog raises them, so it reads as six.

**Amended by
[ADR-295](ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)**:
`ProductAttributesChangedDomainEvent`, which only Catalog's own cache reads,
carries its write's clock and leaves `LastEventAt` alone, so "the newest event
it raised" above reads as the newest one Catalog announces.

**Amended by
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)**:
`ProductRenamed` advances `LastEventAt` as well, so it reads as seven;
`ProductTextChangedDomainEvent`, which only Catalog's own cache reads, carries
its write's clock as the attribute event does.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
