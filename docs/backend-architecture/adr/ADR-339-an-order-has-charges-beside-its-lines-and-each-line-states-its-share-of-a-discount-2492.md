# ADR-339 — An order has charges beside its lines, and each line states its share of a discount (#2492), amending ADR-315, ADR-319 and ADR-337

**Decision.** An order has zero or more charges beside its lines. A charge is a
kind, an amount, a tax category and rate, its discount and its own tax, and an
order has one of a kind at most. A kind is an open code, spelled as a tax
category is. `Order.Place` takes the charges and the discounts from its caller,
and an amendment moves no charge. A discount is a positive amount with an open
code saying what it was, off one product's line, off one charge, or off the
order. Those that name a line or a charge are taken first. One off the order is
then allocated across the lines, never the charges, in proportion to what is
left of each: every share is rounded down to the minor unit, and what that
leaves goes to the line with the most left, then to the next where that one has
no room, so the shares sum to the discount exactly. A discount is at most what
it is taken off, or the order is refused. The line or the charge stores each
amount and its code. A line's discount at another quantity is what it was
granted multiplied by the line's amount and divided by the amount ordered,
rounded half to even
([ADR-067](ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md)), and is
computed from what was granted at every amendment. A line an amendment adds has
none. Tax is on the amount less its discount. `OrderBreakdown` adds the parts:
the total is the lines and the charges less the discounts, plus the tax where
the prices exclude it, and `AuthorisationAmount` is the same with each line and
its discount at the upper bound. The five order events that carry the subtotal
carry `DiscountAmount`, `ChargesAmount` and `Charges`, and each of their lines
`DiscountAmount`, all optional ([§9.2](../09-messaging.md)). An amount the
customer chooses to add at checkout, such as a tip, is a charge, of kind `tip`:
its amount is the customer's, and its tax category the deployment's to name, one
rated at zero where a tip is not taxed. One added after the order is placed is
not a charge.
**Why.** [The order-amounts
design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md)
asks for both (its sections 5.2 to 5.4), and a receipt and a partial refund each
state one line's figures, so a discount that stood on the order alone would have
to be divided by every service that reads one, each with its own rounding. The
design gives the remainder to the largest line. With many lines of one minor
unit that takes more off the line than it costs, so the rest goes on to the
next. The rescaling starts from what was granted because one that started from
the last result would add a rounding at each amendment, and a line amended down
and back would not return to its discount. With a discount at most its line, a
smaller quantity never costs more, so a line packed within its bound never takes
the order past the amount to authorise. A kind is unique on its order so that a
discount, and later a receipt, can name a charge without a second identifier. A
tip is a charge because it is all that a charge is: an amount beside the lines,
fixed when the order is placed, taxed by its own category, and in the total that
is authorised. A field of its own would be the same figure on every contract
under a second name. One given after delivery is different: the payment is
settled by then, and nothing an amendment does may add to it.
**Consequences.** Nothing grants either yet. `PlaceOrderHandler` passes none, so
every order costs what it did, until
[#2493](https://github.com/alexander-shamray/blueprint-backend/issues/2493)
gives Ordering the pricing step that answers with them, the quote that shows
them and the request's member for a tip. They are to be granted only once every
replica runs this release: the one before would amend a discounted line without
moving its discount, and tax it as though it had none. The opaque reference the
design puts beside a discount's code is not stored, since the reservation it
belongs to is #2493's. A proportional discount grows with a line packed above
what was ordered, which a pricing rule that meant a fixed sum pays for. The
buyer's order view shows the total and not yet what it is made of.

**Amended by
[ADR-341](ADR-341-the-buyers-order-detail-says-what-its-total-is-made-of-as-ordering-added-it-up-2492.md)**:
the buyer's order detail shows what the total is made of.

**Amended by
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)**:
a pricing step grants an order its charges, and the request carries a tip. No
step grants a discount yet.

**Amended by
[ADR-347](ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)**:
a pricing service may grant an order discounts, which the built-in rule does
not. What it puts beside a discount's code is still not stored.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
