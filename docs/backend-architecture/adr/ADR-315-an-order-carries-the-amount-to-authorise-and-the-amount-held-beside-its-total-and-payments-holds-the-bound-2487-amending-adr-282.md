# ADR-315 — An order carries the amount to authorise and the amount held beside its total, and Payments holds the bound (#2487), amending ADR-282

**Decision.** Each order line stores its upper bound: its quantity raised by its
product's tolerance and cut to its unit's places, by
`UnitsOfMeasure.UpperBound`, from the merged quantity when the order is placed.
The order stores `AuthorisationAmount`, the sum of its lines' amounts at their
upper bounds, fixed then, and `HeldAmount`, `PaymentAuthorised.Amount` as
`ConfirmOrder` now carries it in an optional member: what a channel that holds
holds, and on a payment on delivery, which holds nothing
([ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)),
what is due. `PlaceOrder` judges the checkout ceiling on the authorisation
amount. `OrderPlaced` carries it, §9.6's saga keeps it and sends it on
`AuthorisePayment`, and Payments records it beside the total and compares
`AuthorisePayment`'s amount with it exactly. A new intent on a channel whose
provider states both `HoldBeforeCapture` and `PartialCapture` is opened for the
authorisation amount, and on any other for the total; the first unit reads no
provider, so an order whose authorisation amount differs from its total is
handed back unopened and opened again with the channel's answer, which amends
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
one opening unit for such an order. A resend on an existing intent is answered
when it asks for the record's authorisation amount or the intent's own amount,
which amends
[ADR-049](ADR-049-a-cancellation-payments-has-recorded-declines-the-authorisation-that-follows.md)'s
rule that it ask for the intent's. Capture still takes the record's total. Every
column is nullable with no backfill, and a null reads as the total, the
quantity, or for a confirmed order the authorisation amount.
**Why.** A product sold by weight is packed to what the scale says, which may be
above what was ordered, and
[ADR-311](ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)
kept every tolerance at zero because the amount authorised was the total, so an
overweight line would cost more than was held. The upper bound is stored rather
than derived because the line's quantity may later follow what was packed, and
the customer was told the amount at checkout; the authorisation amount because
lines may be added to an order later. The ceiling is judged on the authorisation
amount because it is the larger number every consumer records. A channel that
does not hold is asked for the total since charging a margin and refunding it is
the outcome this exists to avoid;
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)
returns a charge taken in one step anyway, and a payment on delivery collects
what is due then. One that holds but captures only in full is asked for the
total too, since the despatch captures the total and it would refuse a part.
The capabilities are read between the units, as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)
reads Start, since it keeps the call that opens a payment out of the order's
lock; with no margin the two amounts are one and nothing extra is read. The
columns are nullable because the release beside this one inserts rows without
them, and every row before them was placed when the authorisation amount was the
total.
[ADR-282](ADR-282-version-2-of-four-contracts-carries-decimal-quantities-and-a-message-is-published-in-one-version-2485.md)
had Payments record the total because the saga asked for it, and said the two
would change to the authorisation amount in one release: this is that release,
and while every tolerance is still zero both sides read the same number, so
neither can refuse the other during the rollout.
**Consequences.** `PublishProductValidator` still refuses every tolerance but
zero: lifting it waits until this release runs in every deployment, by
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s
order, since an older saga or Payments would compare the total with an
authorisation amount. A redelivered `AuthorisePayment` on a channel that does
not hold asks for an amount its intent does not record, which is why the resend
check admits two. An order with a margin costs one more unit of work and one
capability read at the provider each time its payment starts. A payment on
delivery holds nothing and has the total due, so a line packed above it within
its tolerance is still above what was authorised, which the amendment that
follows has to handle as a supplement.

**Amended by
[ADR-316](ADR-316-the-bffs-quote-returns-the-authorisation-amount-and-a-product-may-be-published-with-a-quantity-tolerance-2487.md)**:
"`PublishProductValidator` still refuses every tolerance but zero" above no
longer holds. It admits a tolerance from zero to one, so the lift no longer
waits.

**Amended by
[ADR-323](ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md)**:
"a payment on delivery collects what is due then" above holds only up to the
total the payment was opened for. An order amended above it is due that total
on delivery, and a collection of the higher one is a mismatch for a person.

**Amended by
[ADR-326](ADR-326-a-payment-on-delivery-is-never-due-above-the-amount-it-was-opened-for-2695.md)**:
no order paid on delivery is amended above that total, since the amount held
is the total and an amendment is bounded by it, so the note above describes
a case that does not occur; an overweight line that takes the total above it
is still the supplement's.

**Amended by
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)**:
where a deployment's prices exclude tax, `AuthorisationAmount` is the lines at
their upper bounds and the tax on each of them, as the total is the lines and
their tax.

**Amended by
[ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)**:
`AuthorisationAmount` is the lines at their upper bounds, each less its discount
there, and the order's charges less theirs, with the tax on each where the
prices exclude it.


**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
a charge taken in one step is no longer returned. A channel that states it holds
and charges the margin has it kept until a person refunds it, on an error line
that names the amounts.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
