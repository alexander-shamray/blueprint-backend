# ADR-334 — A packer replaces or adds a product where the customer allowed it at checkout (#2490), amending ADR-319 and ADR-330

**Decision.** An amendment may put products on the order beside the quantities
it moves. Each is a product, a quantity and, for a replacement, the line it
goes in place of, which the same amendment sets to zero; one naming no line
goes beside them all. Each takes a line of its own, with an id of its own,
ordered at zero and bounded by the quantity given, and a replacement's keeps
the line it replaced. The customer decides whether this may happen at all:
`PlaceOrder` takes `substitution`, one of `allow`, `ask` and `refuse`
(`SubstitutionPolicies`), `ask` where it is left out, and the order stores it.
Under `allow` such an amendment is applied at once, on
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)'s
terms, the new total at most the amount held; under the other two it is
refused, and an amendment of quantities alone is under no policy. The price is
the one Ordering holds in the order's currency at that moment, and what
`PlaceOrder` would refuse of a product is refused here under the same codes:
one with no available price, a quantity off its step, one too small to cost
anything. A product on a line with a quantity above zero is amended on that
line and may not be added; one whose line was packed to zero may be, on a new
line, and no product is ever on two lines with a quantity. An order's lines,
those at zero counted, stay within `OrderLimits.MaxLines`, and a product goes
on at no more than `OrderLimits.MaxQuantity`; either is refused as any
amendment past the order's bounds is. `Ordering.V2.AmendOrder` and the packing
workspace's amendment carry the products as an optional `added`; each line of
`Ordering.V2.OrderAmended` carries `ReplacesLineId`, optional too; and the
packing order read shows the policy and each line's `replacesLineId`.
**Why.** This amends
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md),
whose amendment could only move the quantity of a line the order had, and
[ADR-330](ADR-330-staff-pack-an-order-under-a-claim-on-orderings-own-routes-behind-a-permission-of-their-own-2488.md),
whose workspace offered no more
([the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
section 5.6a). A shelf found empty left a packer one act, to take the line
out, although the next product along would often have suited. Whether it would
is the customer's to say and not the packer's, so it is asked before anybody
packs, where the order is placed. Saying nothing is not agreeing, so the
default is `ask` and not `allow`; and an order older than the question, whose
customer was never asked, reads as `refuse`. The amount held stays the ceiling
because it is all there is to take the money from. The price is read here and
never sent, as at placement, so neither a picking service nor a packer can
name one. The bound is what was given because the product was already in hand
when it was put in, so there is no later weighing for its tolerance to cover.
The replaced line is kept, at zero, and the new one is ordered at zero, so the
order still shows what was asked for. A later amendment may take a replacement
back, raising the one and lowering the other. Every consumer of `OrderAmended`
already takes both lines: Inventory sums a product's, the BFF replaces them
all, and Payments reads the total.
**Consequences.** `ask` is refused as `refuse` is, with a detail that says
why, until the order can put a proposal to its customer and take the answer,
which is the rest of
[#2490](https://github.com/alexander-shamray/blueprint-backend/issues/2490);
so until then an order whose client does not send `allow` is packed as it was
before. A replacement dearer than the room under the amount held is refused
under `allow` as well, for the same reason. A product sold by weight goes in
at a multiple of its step, and an amendment after it takes it down to what the
scale said but never up. A line at zero counts against the limit because it
still travels on the order's events, whose consumers hold them to the same
number, so an order placed at the limit takes nothing more. A picking service
sends `added` only once every replica runs this release: one before it ignores
the member, applies the quantities alone and keeps the amendment's id, and the
repeat then changes nothing.

**Amended by
[ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)**:
under `ask` such an amendment is put to the customer, and applied once they
accept it.

**Amended by
[ADR-358](ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)**:
where the order's lines say a location, a product put on it takes the replaced
line's or one of theirs.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
