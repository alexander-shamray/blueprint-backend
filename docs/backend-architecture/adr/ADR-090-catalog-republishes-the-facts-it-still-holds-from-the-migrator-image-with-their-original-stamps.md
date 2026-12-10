# ADR-090 — Catalog republishes the facts it still holds, from the migrator image, with their original stamps

**Decision.** Catalog's migrator image takes `Republish:Enabled=true` and then
stages the catalogue again on the Broker lane instead of migrating: for every
product a `ProductPublished`, stamped `PublishedAt` and carrying the name,
thumbnail and price the product has now; a `PriceChanged` stamped
`LastEventAt` where a product not withdrawn has been repriced since it was
published; and a `ProductDiscontinued` stamped `WithdrawnAt` where it is
withdrawn. `Republish:Id` limits the run to one product, and an id that
does not parse refuses the host rather than widening the run. Every row gets a
new `MessageId` and, as its own `OccurredAt`, the time of the run; the
payload's stamp is the event's own. The run reads and writes through the
runtime connection string, `ConnectionStrings:Catalog`, and the host refuses
to build without it. The three statements commit together, the run needs no
environment gate, and it exits non-zero when it fails or when the named
product does not exist. [§6.6](../06-cqrs.md)'s rebuild procedure for
`ordering.ProductPrices` and `ordering.Products` is this run.

**Why.** Ordering holds no source of truth for a price or a name, so a lost
row, a restore or a product published before `ordering-catalog-events` was
bound can only be repaired from Catalog, and until it is every order that
names the product fails with a 422 and no error in any log. A stamp of `now`
would defeat the guards the projection relies on: its withdrawal watermark
compares against the event's own `OccurredAt`, so a fresh one re-lists every
product ever discontinued. Catalog keeps exactly the stamps the three events
need, which is what [ADR-075](ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)
added `LastEventAt` for. A fresh `MessageId` is what lets a second run
deliver, since the inbox drops a repeated one
([§9.5](../09-messaging.md)); the projection's strict `UpdatedAt`
comparison is what makes the redelivery of a fact it already has a no-op.
The row's own `OccurredAt` is the run's, because the outbox ages and claims
by it ([§9.4](../09-messaging.md)) and a catalogue's worth of rows aged from
last year's stamps would page `OutboxBrokerLaneStalled` for a backlog that is
minutes old. The migrator image carries it because it is the
one deliverable that is a job, with Catalog's context and the SQL-only shape
[§4.2](../04-solution-structure.md) already gives the seeder, and adding it
needs no HTTP surface, permission or realm client. An endpoint on Catalog's
API was rejected for those three. The run takes the runtime login and not the
migrator's, because the migrator holds `db_ddladmin` and `db_datawriter` and
no read role ([§7.1](../07-persistence.md)), while the runtime has DML on the
schema and stages these same rows in ordinary operation, so a data run holds
no DDL rights.

**Consequences.** The replay is the current state of each product with the
stamps it was given, not its history: a price held between the first and the
last change is not kept anywhere, and a withdrawn product gets no
`PriceChanged`, only the publication carrying the price it held at withdrawal.
Ordering ends in the state a product that had never lost a row would
be in, which is all a rebuild needs. This is the one run of a migrator image
that reads the runtime key, which [§7.1](../07-persistence.md)'s name boundary
otherwise reserves for hosts, so its Job is given the runtime Secret and never
the migrator's. Nothing in the chart runs it: the pre-upgrade hook stays a
migration, and a cluster operator starts a Job from the migrator image with
the flag set. Each run stages the whole catalogue again whether or not
Ordering needed it, so a catalogue of any size costs outbox volume that the
retention purge ([§9.4](../09-messaging.md)) reclaims, and a repeated run
repeats it. `messaging.delivery.lag` measures from the payload's stamp
([§13.3](../13-observability.md)), so the consumers record lags as old as the
products while the backlog drains, and `DeliveryLagHigh` can fire on Ordering
during a republish: that is the republish, not a fault. A product published or
repriced while the run reads it is announced by its own commit as well, and the
later stamp wins. The run does not touch Ordering, so it cannot say which rows
were missing, and it announces nothing for a product Catalog itself has lost.

**Amended by
[ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)**:
the run stages a fourth event, `ProductIdentifiersChanged`, so "three
statements" and "three events" above read as four, and `ProductPublished`
carries the identifiers the product has now. `LastEventAt` may now stamp a
change of identifiers, so "repriced since it was published" reads as "has
raised a later event since it was published".

**Amended by
[ADR-284](ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)**:
`ProductPublished` carries the product's names per locale too, as the
product has them now.

**Amended by
[ADR-292](ADR-292-a-product-has-a-status-and-a-draft-is-in-no-public-read-no-price-quote-and-no-republish-2521-amending-adr-090-and-adr-179.md)**:
a draft is never announced, so "for every product" above reads as "for every
published product", and a named draft is a run that exits non-zero.

**Amended by
[ADR-293](ADR-293-a-seller-drafts-a-product-and-publishes-it-and-either-side-sets-its-own-suspension-2521.md)**:
the run also stages each published product's current suspension mark,
`ProductSuspended` or `ProductResumed` at the stamp of its newest change, as
[ADR-291](ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)
asks; a product never suspended has none. One more statement stages either
event, so the statements read as five and the events as six, and the stamps
Catalog keeps include `SuspensionChangedAt`. A suspension's stamp advances
`LastEventAt` too, at which the price and identifiers rows are stamped.

**Amended by
[ADR-304](ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md)**:
the run also stages `ProductRenamed`, with the names a product has now, on the
price change's terms, so the statements read as six and the events as seven.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
