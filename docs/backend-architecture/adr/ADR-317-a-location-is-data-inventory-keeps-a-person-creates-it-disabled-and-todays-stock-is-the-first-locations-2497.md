# ADR-317 — A location is data Inventory keeps, a person creates it disabled, and today's stock is the first location's (#2497)

**Decision.** Inventory keeps `Location`, a place stock is kept: a code up to
`Location.MaxCodeLength` of visible characters with no space at either end,
unique in the column's collation and never changed, since another system finds
the location by it; a name up to `Location.MaxNameLength` for a person; a rank,
zero or more, the order in which locations are tried, lowest first; and whether
it is enabled. A location is never removed, and raises nothing, since no other
context reads it. An operator holding `inventory:admin` creates one through
`POST /v1/inventory/locations`, `CreateLocationCommand`, keyed
([ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)),
renames it through `PUT /v1/inventory/locations/{id}/name` and re-ranks it
through `PUT /v1/inventory/locations/{id}/rank`, both convergent, and reads
every location, by rank and then code, in one response through `GET
/v1/inventory/locations`: a collection its own write bounds, since a creation
past `Location.MaxLocations` is refused, which is the first of
[§6.5](../06-cqrs.md)'s exceptions to
[ADR-016](ADR-016-cursor-pagination-by-default.md).
The migration that adds the table adds one location, enabled, ranked first,
under a fixed id, and that location is what today's stock, one pool per
product, stands for. A location a person creates is disabled, and nothing
enables one yet.
**Why.** A shop that keeps stock in several places, some of it counted by an
external system, cannot be served by one pool per product, and #2497 moves the
pool to a row per location; the location has to exist, with the code that
system knows it by, before any stock can be keyed on it. The list is the
platform's rather than an import's, so that an external system's every storage
bin cannot appear on a running shop. The code is fixed because a changed code
would silently re-point every figure that names it. A location is created
disabled because a disabled location counts towards no availability and takes
no reservation, which is exactly what one that holds no stock does: while stock
is one pool, an enabled second location would claim a share of stock it does
not hold. The first location is a migration's row rather than a seeder's, so
that a deployment that changes nothing has one location in every environment,
and its id is fixed so that the migrations that move stock and reservations onto
it can name it.
**Consequences.** Until the rest of #2497 lands, a location a person creates is
a name and a code with no effect: it cannot be enabled, holds no stock and takes
no reservation, and the first location cannot be disabled. A location's code
cannot be corrected once created, and a mistaken one is left disabled and a new
one made. The first location's code and name are the migration's and the same
in every deployment, and a deployment renames it if it wants another name. The
list is bounded rather than paged, so a deployment with more locations than the
bound needs a change of its own.

**Note, 2026-12-28.** A code is also never `.` or `..`, by
[ADR-212](ADR-212-a-value-spliced-into-an-outbound-path-segment-is-never-a-dot-segment-2165-amending-adr-084-and-adr-117.md):
the ERP connector carries it as a path segment.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
