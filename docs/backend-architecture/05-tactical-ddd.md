# 5. Tactical DDD

## 5.1 The building blocks

| Block | Definition | Test |
|---|---|---|
| **Entity** | Has identity that persists through change. | Two instances with the same ID are the same thing regardless of other fields. |
| **Value object** | Defined entirely by its values; immutable. | Two instances with equal values are interchangeable. |
| **Aggregate** | A cluster of entities and value objects with one root, forming a consistency boundary. | Can you state an invariant that must hold across all of it, atomically? |
| **Aggregate root** | The only entity outside code may hold a reference to. | Every path into the aggregate goes through it. |
| **Domain event** | A record that something meaningful happened, in past tense. | A domain expert would recognise the name. |
| **Repository** | Collection-like access to aggregate roots. One per aggregate. | It loads and saves whole aggregates, never fragments. |
| **Domain service** | Logic that belongs to no single aggregate. | It genuinely spans aggregates or needs external data. Rare — be suspicious. |

## 5.2 Strongly typed identifiers

Primitive `Guid` identifiers allow `GetOrder(customerId)` to compile. Typed IDs
make that a compile error, which over the lifetime of a system prevents a
recurring class of bug at essentially zero cost.

Every `Service` in this chapter's samples and names stands for the service
that owns the aggregate; in the reference domain it is spelled out, and
[E.3.1](appendix-e-reference-domain.md#e31-5-the-order-samples)
holds each spelling.

```csharp
namespace Service.Domain.Orders;

public readonly record struct OrderId(Guid Value)
{
    // Version 7 rather than 4: the leading 48 bits are a millisecond
    // timestamp, so every identifier carries when it was made. Read the trap
    // below before assuming that also makes it a sequential key.
    public static OrderId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
```

> **Trap — a time-ordered Guid is not a sequential key in SQL Server.** UUIDv7
> puts its timestamp in the **first** six bytes. `uniqueidentifier` compares the
> **last** six first and works backwards from there, so it never reaches the
> timestamp until every random byte has already decided the order. Version 7
> values therefore arrive in a clustered index as scattered as version 4 ones,
> and the page splits the version was reached for happen anyway.
>
> This is the shape the blueprint deploys, not a hypothetical:
> `HasKey(o => o.Id)` ([§7.2](07-persistence.md)) leaves SQL Server to make
> that primary key clustered, which it does by default.
>
> What version 7 actually buys is a creation time readable inside every
> identifier, which earns its place for support and forensics on its own. If
> insert locality ever becomes the binding constraint, the fix is a physical
> one — a different column type, or a clustered key that is not the identifier
> — and it belongs in §7 with the rest of the storage shape rather than here.

## 5.3 Value objects

```csharp
namespace Service.Domain.Common;

public readonly record struct Money
{
    public decimal Amount { get; }
    public string Currency { get; }

    private Money(decimal amount, string currency)
    {
        // On the way out of a decimal(19,4) column as well as in through Of:
        // the column hands back four places for a currency of two, and the
        // wire carries the scale it is given (ADR-067).
        Amount = decimal.Round(amount, CurrencyMinorUnits.Of(currency), MidpointRounding.ToEven);
        Currency = currency;
    }

    public static Money Of(decimal amount, string currency)
    {
        if (amount < 0)
            throw new DomainException("Money cannot be negative.");

        // Letters as well as length: "1$?" is three characters and no
        // currency, and a guard that admits it makes the exception message a
        // stricter claim than the type keeps.
        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetter))
            throw new DomainException("Currency must be a 3-letter currency code.");

        // The currency's own exponent, half to even: none for the yen, three
        // for the dinar (ADR-067).
        return new Money(
            decimal.Round(amount, CurrencyMinorUnits.Of(currency), MidpointRounding.ToEven),
            currency.ToUpperInvariant());
    }

    public static Money Zero(string currency) => Of(0m, currency);

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new Money(left.Amount + right.Amount, left.Currency);
    }

    // Of, so that taking off more than there is throws.
    public static Money operator -(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return Of(left.Amount - right.Amount, left.Currency);
    }

    public static Money operator *(Money money, decimal quantity)
    {
        // Without this guard the operator is a back door past Of: a negative
        // quantity would construct the negative Money the factory refuses.
        if (quantity < 0)
            throw new DomainException("Money cannot be multiplied by a negative quantity.");

        // The platform's one line amount, so a quote and an order agree (ADR-268).
        return new Money(LineAmount.Of(money.Amount, quantity, money.Currency), money.Currency);
    }

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (left.Currency != right.Currency)
        {
            throw new DomainException(
                $"Cannot combine {left.Currency} with {right.Currency}.");
        }
    }
}
```

The constructor is private and `Of` is the only way in. An invalid `Money`
cannot be constructed, so no code downstream needs to check for one. This is the
**always-valid** principle, and applying it consistently removes a surprising
amount of defensive code from the rest of the system.

**The rounding is the currency's, not the type's.** `Of` takes its exponent
from `CurrencyMinorUnits` in `Common.Domain`, ISO 4217's minor units held once
for every context that keeps its own `Money`
([ADR-067](adr/ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md)).
`LineAmount` beside it multiplies a unit price by a quantity and rounds the
same way; the operator above and the BFF's quote and order view call it, so a
line costs the same wherever it is shown
([ADR-268](adr/ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)).
Those are what the contexts share here: the value object itself stays
each context's, as [§4.3](04-solution-structure.md) asks.

## 5.4 An aggregate

`Order` is the core aggregate of the blueprint. Note what it does *not* have:
public setters, a parameterless public constructor, references to other
aggregates by object, or any knowledge of persistence.

```csharp
namespace Service.Domain.Orders;

public sealed class Order : AggregateRoot<OrderId>
{
    private readonly List<OrderLine> _lines = [];
    private readonly List<OrderCharge> _charges = [];
    private readonly List<AmendmentProposal> _proposals = [];
    private readonly List<PriceProposal> _priceProposals = [];

    public CustomerId CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public Address ShippingAddress { get; private set; }
    public DateTimeOffset PlacedAt { get; private set; }

    // What the customer said at checkout of a product they did not order (ADR-334).
    public SubstitutionPolicy Substitution { get; private set; }

    // The erasure requests the customer was already under when the order was placed (ADR-099).
    public IReadOnlyList<Guid> ErasedUnder { get; private set; } = [];
    public IReadOnlyList<OrderLine> Lines => _lines.AsReadOnly();

    // What the order costs beside its lines, one of a kind at most (ADR-339).
    public IReadOnlyList<OrderCharge> Charges => _charges.AsReadOnly();

    // Every amendment the customer was asked about, at most one of them pending (ADR-335).
    public IReadOnlyList<AmendmentProposal> Proposals => _proposals.AsReadOnly();
    public AmendmentProposal? OpenProposal => _proposals.SingleOrDefault(p => p.State is ProposalState.Open);

    // The one the order stands still for: open, or accepted and waiting for its payment (ADR-379).
    public AmendmentProposal? PendingProposal =>
        _proposals.SingleOrDefault(p => p.State is ProposalState.Open or ProposalState.AwaitingPayment);

    // Every new price the customer of the unpaid order was asked about, at most one of them open (ADR-420).
    public IReadOnlyList<PriceProposal> PriceProposals => _priceProposals.AsReadOnly();
    public PriceProposal? OpenPriceProposal =>
        _priceProposals.SingleOrDefault(p => p.State is ProposalState.Open);

    // Whether a line's tax is part of its price, as the deployment's table said
    // when the order was placed (ADR-337).
    public bool PricesIncludeTax { get; private set; } = true;

    // Summed from what the lines and the charges store, tax included, and
    // never columns (ADR-337, ADR-339). OrderBreakdown holds the one rule that
    // makes a total of them.
    public Money Subtotal => Sum(line => line.LineTotal);
    public Money DiscountTotal => Sum(line => line.DiscountAmount) + SumCharges(charge => charge.DiscountAmount);
    public Money ChargesTotal => SumCharges(charge => charge.Amount);
    public Money TaxTotal => Sum(line => line.TaxAmount) + SumCharges(charge => charge.TaxAmount);
    public Money Total => Breakdown().Total();

    // Stored, unlike the total, since each line's upper bound is fixed at
    // placement (ADR-315). Null on a row older than the column, which was placed
    // with no tolerance, so the amount is the sum at each line's bound, which
    // no amendment moves (ADR-319).
    private decimal? _authorisationAmount;
    public Money AuthorisationAmount =>
        _authorisationAmount is { } amount
            ? Money.Of(amount, _currency)
            : Sum(line => line.UpperAmount);

    // What the payments authorised, each supplement applied included, less what
    // a capture left or an amendment gave back after one; an amendment is judged
    // against it (ADR-315, ADR-379, ADR-410).
    private decimal? _heldAmount;
    public Money? HeldAmount =>
        _heldAmount is { } held ? Money.Of(held, _currency)
        : Status is OrderStatus.Confirmed or OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Delivered
            ? AuthorisationAmount
            : null;

    private bool _paymentCaptured;
    private decimal? _paymentKept;   // Of the first payment (ADR-410).

    // Zero until an amendment changes the order, then one above the last; the
    // amendments applied or put to the customer, by id, so a repeat however
    // late changes nothing (ADR-319, ADR-335, ADR-381).
    public int Revision { get; private set; }
    public IReadOnlyList<Guid> Amendments { get; private set; } = [];

    // How long the prices are held, as the rules said when the order was placed, and the latest a hold or a
    // proposal may run to; all three null where the prices are held to no time (ADR-418).
    public DateTimeOffset? PriceHeldUntil { get; private set; }
    public TimeSpan? PriceWindow { get; private set; }
    public DateTimeOffset? PriceLimit { get; private set; }
    public int PaymentAttempt { get; private set; } = 1;

    // Who holds the order for packing; null where nobody does or the claim has
    // lapsed, which nothing sweeps (ADR-330).
    private PackerId? _packingClaimedBy;
    private DateTimeOffset? _packingClaimedAt;
    public PackerId? PackerAt(DateTimeOffset now, TimeSpan claimTimeout) =>
        _packingClaimedAt is { } since && now - since < claimTimeout ? _packingClaimedBy : null;

    /// <summary>
    /// An immutable copy of the lines, for events. `Lines` returns a read-only
    /// *view* over the live list, so an event holding it would keep changing
    /// after the fact — a record of what happened must not track what happens
    /// next.
    /// </summary>
    private IReadOnlyList<OrderLineSnapshot> SnapshotLines() =>
        [.. _lines.Select(l =>
            new OrderLineSnapshot(
                l.Id,
                l.ProductId,
                l.Quantity,
                l.UnitPrice,
                l.Unit,
                l.OrderedQuantity,
                l.Replaces,
                l.ProductName,
                new LineTax(l.Tax.Category, l.Tax.Rate, l.TaxAmount),
                l.DiscountAmount,
                l.Location,
                l.Batches))];

    // SnapshotCharges copies the charges the same way.

    private OrderBreakdown Breakdown() => new(Subtotal, TaxTotal, PricesIncludeTax, DiscountTotal, ChargesTotal);

    private Money Sum(Func<OrderLine, Money> amount) =>
        _lines.Aggregate(Money.Zero(_currency), (sum, line) => sum + amount(line));

    private Money SumCharges(Func<OrderCharge, Money> amount) =>
        _charges.Aggregate(Money.Zero(_currency), (sum, charge) => sum + amount(charge));

    private readonly string _currency;

    // EF Core materialisation only.
    private Order() { }

    private Order(OrderId id, CustomerId customerId, Address shippingAddress, string currency, DateTimeOffset placedAt)
    {
        Id = id;
        CustomerId = customerId;
        ShippingAddress = shippingAddress;
        _currency = currency;
        PlacedAt = placedAt;
        Status = OrderStatus.Draft;
    }

    public static Order Place(
        CustomerId customerId,
        Address shippingAddress,
        IEnumerable<OrderItem> items,
        string currency,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset now,
        SubstitutionPolicy substitution = SubstitutionPolicy.Ask,
        bool pricesIncludeTax = true,
        IReadOnlyList<ChargeItem>? charges = null,
        IReadOnlyList<DiscountItem>? discounts = null,
        OrderId? id = null,
        PriceHoldRules? hold = null,
        string? paymentChannel = null)
    {
        // Of rather than a bare assignment: the order's currency is what every
        // line is checked against, so an unvalidated one makes AddLine's
        // comparison meaningless and Money.Zero(_currency) throw later, far
        // from the call that caused it. The validator refuses a malformed code
        // at the edge; the aggregate does not depend on having been called
        // through one.
        string normalised = Money.Zero(currency).Currency;

        var order = new Order(id ?? OrderId.New(), customerId, shippingAddress, normalised, now)
        {
            ErasedUnder = [.. erasedUnder.Distinct()],
            Substitution = substitution,
            PricesIncludeTax = pricesIncludeTax
        };

        Dictionary<ProductId, decimal> tolerances = [];
        foreach (OrderItem item in items)
        {
            if (tolerances.TryGetValue(item.Product, out decimal held) && held != item.Tolerance)
                throw new DomainException("A product cannot appear twice with different tolerances.");

            tolerances[item.Product] = item.Tolerance;
            order.AddLine(item);
        }

        if (order._lines.Count == 0)
            throw new DomainException("An order must contain at least one line.");

        foreach (ChargeItem charge in charges ?? [])
            order.AddCharge(charge);

        // Off the line or the charge each names, and the order's own off the
        // lines in proportion to what is left of them, so that every line
        // states its share and the shares sum to it exactly (ADR-339).
        order.Discount(discounts ?? []);

        // From the merged quantity, as the checkout ceiling judges it, and
        // fixed here: the amount the customer is told they may be charged.
        foreach (OrderLine line in order._lines)
        {
            line.FixUpperBound(tolerances[line.ProductId]);
            line.Reprice(pricesIncludeTax);
        }

        foreach (OrderCharge charge in order._charges)
            charge.ApplyTax(pricesIncludeTax);

        order._authorisationAmount = OrderBreakdown
            .Of(
                normalised,
                pricesIncludeTax,
                order._lines.Select(l => (l.UpperAmount, l.DiscountOn(l.UpperAmount), l.Tax)),
                order._charges)
            .Total()
            .Amount;

        if (hold is { Enabled: true })
            order.HoldPrices(hold, now);

        order.Status = OrderStatus.AwaitingStock;
        // Lines travel with the event: the integration contract needs them so
        // the stock owner can reserve stock (§9.6), and a handler must not have to
        // reload the aggregate to find out what was ordered.
        order.Raise(
            new OrderPlacedDomainEvent(
                order.Id,
                customerId,
                order.Total,
                order.SnapshotLines(),
                order.ErasedUnder,
                now,
                order.AuthorisationAmount,
                order.Breakdown(),
                order.SnapshotCharges(),
                order.PriceHeldUntil,
                order.PriceLimit,
                paymentChannel));

        return order;
    }

    private void HoldPrices(PriceHoldRules hold, DateTimeOffset now)
    {
        TimeSpan window = hold.WindowFor(_currency, _lines.Select(line => line.UnitPrice.Amount), Total.Amount);

        PriceWindow = window;
        PriceHeldUntil = now + window;
        PriceLimit = now + hold.OverallLimit;
    }

    private void AddLine(OrderItem item)
    {
        EnsureLine(item.Unit, item.Quantity, item.UnitPrice);

        OrderLine? existing = _lines.SingleOrDefault(l => l.ProductId == item.Product);
        if (existing is not null)
        {
            // The merge keeps the price already held, so a second line at a
            // different one would silently reprice the first line's quantity
            // as well — a Total no consumer could derive from the request.
            if (existing.UnitPrice != item.UnitPrice)
                throw new DomainException("A product cannot appear twice at different prices.");
            if (existing.Unit != item.Unit)
                throw new DomainException("A product cannot appear twice in different units.");
            if (existing.Tax != (item.Tax ?? TaxRate.None))
                throw new DomainException("A product cannot appear twice at different tax rates.");
            if (existing.Location != item.Location)
                throw new DomainException("A product cannot appear twice at different locations.");

            existing.IncreaseQuantity(item.Quantity);
        }
        else
        {
            _lines.Add(OrderLine.For(item));
        }
    }

    // What every new line is held to, at placement and in an amendment alike.
    private void EnsureLine(string unit, decimal quantity, Money unitPrice)
    {
        if (quantity <= 0)
            throw new DomainException("Quantity must be positive.");
        if (UnitsOfMeasure.DecimalPlacesOf(unit) is not { } places)
            throw new DomainException("A line's unit must be one the platform lists.");
        // The unit's places, which the column's cover: a finer one would be rounded without a word (ADR-268).
        if (decimal.Round(quantity, places) != quantity)
            throw new DomainException("A quantity has no more decimal places than its unit allows.");
        if (unitPrice.Currency != _currency)
            throw new DomainException("All lines must share the order currency.");
    }

    // Where the stock service holds each product, written over what the order asked for;
    // null from one that did not say (ADR-358).
    public void ConfirmStock(DateTimeOffset now, IReadOnlyDictionary<ProductId, LocationId>? heldAt = null)
    {
        EnsureStatus(OrderStatus.AwaitingStock);
        foreach (OrderLine line in _lines)
        {
            if (heldAt?.TryGetValue(line.ProductId, out LocationId location) is true)
                line.HoldAt(location);
        }

        Status = OrderStatus.AwaitingPayment;
        Raise(new OrderStockConfirmedDomainEvent(Id, Total, now));
    }

    // The amount held is null from a saga older than it, which asked for the
    // authorisation amount.
    public void ConfirmPayment(PaymentReference reference, DateTimeOffset now, decimal? heldAmount = null)
    {
        EnsureStatus(OrderStatus.AwaitingPayment);
        if (OpenPriceProposal is not null)
            throw new DomainException("A new price is waiting for the customer's answer.");
        _heldAmount = (heldAmount is { } held ? Money.Of(held, _currency) : AuthorisationAmount).Amount;
        Status = OrderStatus.Confirmed;
        LowerHeld();   // A capture may have been reported already.
        // Total and Lines are required by the V2.OrderConfirmed contract (§9.1);
        // the mapper has only the event to work from.
        Raise(
            new OrderConfirmedDomainEvent(
                Id,
                CustomerId,
                reference,
                ShippingAddress,
                Total,
                SnapshotLines(),
                ErasedUnder,
                now,
                Breakdown(),
                SnapshotCharges(),
                PriceHeldUntil is not null));
    }

    // Holds a confirmed order for one packer, who may take it again to keep it (ADR-330).
    public void StartPacking(PackerId packer, DateTimeOffset now, TimeSpan claimTimeout)
    {
        EnsureStatus(OrderStatus.Confirmed);
        if (PackerAt(now, claimTimeout) is { } holder && holder != packer)
            throw new DomainException("Another packer holds the order.");

        // A lapse writes nothing, so it is known only as the order is next taken (ADR-379).
        if (_packingClaimedAt is { } lapsed && PackerAt(now, claimTimeout) is null)
            Raise(new PackingClaimLapsedDomainEvent(Id, lapsed, now));

        _packingClaimedBy = packer;
        _packingClaimedAt = now;
    }

    // What a line was packed from, in place of what was said before. No amendment, so it moves no
    // quantity and raises nothing; OrderLine.TakeFrom holds it to the line's quantity (ADR-359).
    public void SetBatches(OrderLineId lineId, IReadOnlyList<LineBatch> batches)
    {
        EnsureStatus(OrderStatus.Confirmed);
        OrderLine line = _lines.SingleOrDefault(l => l.Id == lineId)
            ?? throw new DomainException("The order does not have that line.");
        line.TakeFrom(batches);
    }

    public void ReleasePacking()
    {
        _packingClaimedBy = null;
        _packingClaimedAt = null;
    }

    // Ends the time the order's content may change, and despatch waits on it (ADR-314).
    // Convergent, so a repeated command, or one behind the despatch, changes nothing.
    public void MarkPacked(DateTimeOffset now)
    {
        if (Status is OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Delivered)
            return;

        EnsureStatus(OrderStatus.Confirmed);
        EnsureNoPendingProposal();   // Its end may change the content this makes final (ADR-335).
        Status = OrderStatus.Packed;
        ReleasePacking();   // Nobody holds an order whose content is final (ADR-330).
        Raise(
            new OrderPackedDomainEvent(
                Id,
                Total,
                SnapshotLines(),
                ErasedUnder,
                now,
                Revision,
                Breakdown(),
                SnapshotCharges(),
                CustomerId,
                PaidSupplements()));   // The accepted proposals' own (ADR-411).
    }

    // Moves the named lines to what was packed, while the order is confirmed
    // (ADR-319). Each is at most its upper bound, or what it holds where the
    // customer accepted more (ADR-335), and the new total at most the amount
    // held. Gives each product added a line of its own, where the customer
    // allowed it (ADR-334).
    public void Amend(
        Guid amendmentId,
        IReadOnlyList<(OrderLineId Line, decimal Quantity)> quantities,
        DateTimeOffset now,
        IReadOnlyList<OrderAddition>? added = null,
        IReadOnlyList<(OrderLineId Line, LocationId To)>? moves = null)
    {
        // Before the status: a repeat behind a later amendment, or behind the packing, must not undo it.
        if (Amendments.Contains(amendmentId))
            return;

        // The order is Confirmed with no proposal pending; nothing is added unless Substitution is Allow; every
        // named line exists once, at zero or more, within its unit's places and what the customer agreed to;
        // a replaced line goes to zero; no product is on two lines with a quantity; not every line is zero,
        // which is a cancellation; what is added is taken from the replaced line's location or one the order is
        // filled from (ADR-358); a line that moves to another location holds something before and after, and no
        // policy judges it (ADR-381); and the new total is at most HeldAmount.
        (IReadOnlyList<ProposedLine> changes, _) =
            Plan(quantities, added ?? [], moves ?? [], consented: false, mayExceedHeld: false);

        Amendments = [.. Amendments, amendmentId];
        Apply(changes, now);
    }

    // Puts the amendment to the customer instead of applying it, by the same
    // rules but for those they are asked about: a product under Ask, a line past
    // both its bound and what it holds (ADR-335), and, where the deployment asks
    // for supplements, a total above the amount held (ADR-379).
    public void Propose(
        Guid amendmentId,
        IReadOnlyList<(OrderLineId Line, decimal Quantity)> quantities,
        DateTimeOffset now,
        TimeSpan consentTimeout,
        IReadOnlyList<OrderAddition>? added = null,
        bool mayExceedHeld = false,
        IReadOnlyList<(OrderLineId Line, LocationId To)>? moves = null)
    {
        if (Amendments.Contains(amendmentId))
            return;

        (IReadOnlyList<ProposedLine> changes, OrderBreakdown breakdown) =
            Plan(quantities, added ?? [], moves ?? [], consented: true, mayExceedHeld);

        Amendments = [.. Amendments, amendmentId];
        // ... keeps it under the amendment's id, with the total and when it
        // expires, and raises OrderAmendmentProposedDomainEvent.
    }

    // The customer's yes, which applies what they were shown and nothing else,
    // or asks for the payment it needs first (ADR-379).
    public void AcceptProposal(ProposalId id, DateTimeOffset now, TimeSpan paymentTimeout)
    {
        AmendmentProposal proposal = OpenProposalOf(id);
        // Not left to the timer, which the broker may deliver late.
        if (now >= proposal.ExpiresAt)
            throw new DomainException("The proposal has expired.");
        EnsureStatus(OrderStatus.Confirmed);

        // ... above HeldAmount the proposal is AwaitingPayment, with a Supplement of the difference
        // under the order's next number, due paymentTimeout from now; otherwise it is Accepted.
        Raise(new OrderAmendmentAcceptedDomainEvent(Id, id, total, now, supplement, proposal.ProposedAt));
        if (supplement is null)
            Apply(proposal.Lines, now);
    }

    // The supplement is paid, so what it was for is applied and it is held beside
    // the rest. A verdict on one no longer waited for changes nothing: the
    // proposal's end already asked for the money to go back (ADR-372).
    public void ApplySupplement(int sequence, DateTimeOffset now)
    {
        if (AwaitingSupplement(sequence) is not { } proposal)
            return;

        EnsureStatus(OrderStatus.Confirmed);
        _heldAmount = (HeldAmount!.Value + Money.Of(proposal.SupplementAmount!.Value, _currency)).Amount;
        proposal.Close(ProposalState.Accepted, now);
        Apply(proposal.Lines, now, sequence);
    }

    // A payment was taken, so what an amendment takes off is given back and is
    // held no longer: a later raise asks for it again (ADR-398). Sequence is zero
    // for the first payment, whose sum alone matters: a supplement is applied by
    // an amendment, after which the order holds its total (ADR-410).
    public void RecordCapture(int sequence, decimal kept)
    {
        if (Status is not (OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment or OrderStatus.Confirmed))
            return;

        _paymentCaptured = true;
        if (sequence == 0)
            _paymentKept = kept;

        LowerHeld();
    }

    // To the total once the order is amended, and until then, when nothing is
    // given back, to what was kept of the payment, but never below the total.
    // Not while a supplement computed from the sum held is waited for; a
    // proposal's close runs it again.
    private void LowerHeld()
    {
        if (!_paymentCaptured
            || Status is not OrderStatus.Confirmed
            || PendingProposal is { State: ProposalState.AwaitingPayment })
            return;

        decimal held = HeldAmount!.Value.Amount;
        decimal kept = Revision > 0 ? 0m : _paymentKept ?? held;
        _heldAmount = Math.Min(held, Math.Max(kept, Total.Amount));
    }

    // CloseUnpaid ends one whose payment was declined or late, and leaves any
    // other. DeclineProposal closes the open one and WithdrawProposal the pending
    // one, and each throws where there is none; ExpireProposal, the answer's
    // timer, changes nothing then.

    // Compare says what an unpaid order would come to at the current prices and
    // changes nothing. CheckHeldPrices holds unchanged prices for longer, or
    // cancels where PriceLimit leaves no time to, or says they moved; Reprice
    // takes them, or puts them to the customer where the order would cost more;
    // AcceptPrice, DeclinePrice and ExpirePriceWait end that question. Taking the current prices, changed or not, or accepting the
    // proposed ones begins the next PaymentAttempt, and nothing else does; none
    // of them moves Revision (ADR-420).

    private void Apply(IReadOnlyList<ProposedLine> changes, DateTimeOffset now, int? supplement = null)
    {
        if (changes.Count == 0)
            return;   // Changes nothing, so raises nothing.

        // ... each change moves the line it names, or adds one under the id it
        // carries. That line's discount is computed again from what it was
        // granted, and its tax at the rate it keeps. No charge moves (ADR-339).

        Revise(now, supplement);
    }

    // ReturnMoved puts a line the stock service could not hold where an amendment
    // said back to where it is held, unless the order was revised since, and
    // revises it as an amendment does (ADR-381).

    private void Revise(DateTimeOffset now, int? supplement = null)
    {
        Revision++;
        LowerHeld();
        Raise(
            new OrderAmendedDomainEvent(
                Id,
                Revision,
                Total,
                SnapshotLines(),
                now,
                Breakdown(),
                SnapshotCharges(),
                supplement,
                OrderedTotal));   // At the quantities it was placed with, which no amendment moves.
    }

    public void MarkShipped(TrackingNumber tracking, DateTimeOffset now)
    {
        EnsureStatus(OrderStatus.Packed);
        Status = OrderStatus.Shipped;
        Raise(new OrderShippedDomainEvent(Id, CustomerId, tracking, now));
    }

    // Origin is recorded, never checked: no invariant here turns on who
    // asked, and §11.4 has already decided whether this caller may. It
    // travels because §9.6's saga has to tell its own echo from a
    // cancellation somebody else caused, and Reason cannot answer that.
    public void Cancel(CancellationReason reason, CancellationOrigin origin, DateTimeOffset now)
    {
        if (Status is OrderStatus.Shipped or OrderStatus.Delivered)
        {
            throw new DomainException(
                $"A {Status} order cannot be cancelled; raise a return instead.");
        }
        if (Status is OrderStatus.Cancelled)
            return;   // Idempotent — cancelling twice is not an error.

        if (PendingProposal is { } proposal)
            Close(proposal, ProposalState.Cancelled, now);
        if (OpenPriceProposal is { } price)
            Close(price, ProposalState.Cancelled, now);

        Status = OrderStatus.Cancelled;
        ReleasePacking();
        Raise(
            new OrderCancelledDomainEvent(
                Id,
                CustomerId,
                reason,
                origin,
                ErasedUnder,
                now,
                PriceHeldUntil is not null));
    }

    private void EnsureStatus(OrderStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainException(
                $"Expected order to be {expected} but it is {Status}.");
        }
    }
}
```

Points worth noticing:

- **`Place` is a factory, not a constructor.** It names the business operation
  and can enforce rules a constructor cannot express cleanly.
- **`_lines` is private; `Lines` is read-only.** Callers cannot bypass `AddLine`
  and its invariants.
- **`Cancel` is idempotent.** Because events arrive at-least-once, aggregate
  methods driven by events should tolerate repetition.
- **`now` is a parameter.** The domain never reads the clock. This makes every
  time-dependent rule trivially testable without freezing time globally.
  `BannedSymbols.txt`, in `Common.Domain`, lists the members that hand it over,
  and the banned-API analyser fails the build of a Domain project that names
  one. It never sees a clock read by a member off the list, such as
  `DateTime.Today`, a `Stopwatch` or the `Guid.CreateVersion7()` that stamps an
  identifier.
- **Other aggregates are referenced by ID**, never by object. `CustomerId`, not
  `Customer`. This is what keeps the aggregate loadable in one query and the
  transaction boundary honest.

## 5.5 Domain events

```csharp
public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

/// <summary>Non-generic, so §7.5 can filter the change tracker by it without a key type.</summary>
public interface IHasDomainEvents
{
    IReadOnlyList<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

/// <summary>Non-generic, so §6.3's one-aggregate assertion can test <c>is IAggregateRoot</c>.</summary>
public interface IAggregateRoot;

/// <summary>
/// §5.1's first row, made executable: identity persists through change, so two
/// entities of the same type with the same Id are the same thing however much
/// else differs between them.
/// </summary>
public abstract class Entity<TId> : IEquatable<Entity<TId>>
    where TId : struct
{
    public TId Id { get; protected set; }

    // Type as well as identifier. A comparison that comes down to the Id alone
    // makes an OrderLine equal to the Order it belongs to the moment the two
    // share a key type, and nothing about that reads as wrong at the call site.
    public bool Equals(Entity<TId>? other) =>
        other is not null &&
        GetType() == other.GetType() &&
        EqualityComparer<TId>.Default.Equals(Id, other.Id);

    public override bool Equals(object? obj) => Equals(obj as Entity<TId>);

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);

    // Declared, not inherited. Without these two, `==` goes on comparing
    // references while `Equals` compares identifiers — the same pair equal by
    // one operator and not the other, in a language where both read the same.
    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) => !(left == right);
}

public abstract class AggregateRoot<TId>
    : Entity<TId>, IAggregateRoot, IHasDomainEvents
    where TId : struct
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();

    // Optimistic concurrency token, mapped to SQL Server rowversion.
    public byte[] Version { get; private set; } = [];
}
```

> **Both markers must be on the base class, and neither failure is loud.** A
> marker used only in a predicate is a filter that silently matches nothing:
> `Entries<IHasDomainEvents>()` returns empty, `CollectAndClear()` returns
> empty, the dispatcher exits early, and the command commits having staged no
> outbox rows at all — no projection, no integration event, no saga start. The
> write succeeds and every downstream mechanism in this document runs on an
> empty list. `IAggregateRoot` fails the same way, more quietly: the
> one-aggregate assertion ([§6.3](06-cqrs.md)) counts zero and never fires.

The events themselves are records in the Domain project, free to carry domain
types — that freedom is the point of keeping them separate from contracts:

```csharp
namespace Service.Domain.Orders.Events;

/// <summary>Immutable copy of a line as it stood when the event was raised.</summary>
/// <remarks>Unit defaulted: an outbox row written before it held a piece (ADR-311). OrderedQuantity
/// defaulted: a row older than it was never amended, so null reads as Quantity (ADR-319). Replaces
/// defaulted: no line of an older row replaced another (ADR-334). ProductName, Tax, Discount, Location and
/// Batches last and defaulted: an older row says none of them (ADR-337, ADR-339, ADR-358, ADR-359).</remarks>
public sealed record OrderLineSnapshot(
    OrderLineId LineId,
    ProductId ProductId,
    decimal Quantity,
    Money UnitPrice,
    string Unit = UnitsOfMeasure.Piece,
    decimal? OrderedQuantity = null,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    LineTax? Tax = null,
    Money? Discount = null,
    LocationId? Location = null,
    IReadOnlyList<LineBatch>? Batches = null);

// What a line or a charge bears, as it stood when the event was raised (ADR-337).
public sealed record LineTax(string? Category, decimal Rate, Money Amount);

// Immutable copy of a charge, which nothing changes once the order is placed (ADR-339).
public sealed record OrderChargeSnapshot(string Kind, Money Amount, Money Discount, LineTax Tax);

// The amount to authorise defaulted: an outbox row older than it
// was placed when every bound was its quantity, so its amount is the total.
// The breakdown and the charges last and defaulted on each event that has
// them: an older row says none (ADR-337, ADR-339). So are the hold's two
// times, which an order held to no time has none of (ADR-418), and the payment
// channel, null where the customer named none.
public sealed record OrderPlacedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    Money? AuthorisationAmount = null,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    DateTimeOffset? PriceHeldUntil = null,
    DateTimeOffset? PriceLimit = null,
    string? PaymentChannel = null) : IDomainEvent;

// PriceHeld, here and on the cancellation, says whether the price was held to a
// time, which the counters of §13.3 ask; false on an older row.
public sealed record OrderConfirmedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    PaymentReference Reference,
    Address ShippingAddress,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    bool PriceHeld = false) : IDomainEvent;

// The revision defaulted: a row older than it was packed unamended. A row older
// than the customer names none (ADR-366), nor does one older than the supplements
// (ADR-411).
public sealed record OrderPackedDomainEvent(
    OrderId OrderId,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    int Revision = 0,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    CustomerId? CustomerId = null,
    IReadOnlyList<int>? SupplementSequences = null) : IDomainEvent;

// The supplement paid for it, or null where none was (ADR-379).
public sealed record OrderAmendedDomainEvent(
    OrderId OrderId,
    int Revision,
    Money Total,
    IReadOnlyList<OrderLineSnapshot> Lines,
    DateTimeOffset OccurredAt,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null,
    int? SupplementSequence = null,
    Money? OrderedTotal = null) : IDomainEvent;

// The whole order as it would stand, beside what it holds now (ADR-335).
public sealed record OrderAmendmentProposedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    Money Total,
    Money HeldAmount,
    IReadOnlyList<ProposedLineSnapshot> Lines,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt,
    OrderBreakdown? Breakdown = null,
    IReadOnlyList<OrderChargeSnapshot>? Charges = null) : IDomainEvent;

// The OrderAmendedDomainEvent of the same unit of work carries the lines, or,
// where there is a supplement, the one raised once it is paid (ADR-379).
public sealed record OrderAmendmentAcceptedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    Money Total,
    DateTimeOffset OccurredAt,
    Supplement? Supplement = null,
    DateTimeOffset? ProposedAt = null) : IDomainEvent;

public sealed record Supplement(int Sequence, Money Amount, DateTimeOffset ExpiresAt);

public sealed record OrderAmendmentClosedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    ProposalState Outcome,
    DateTimeOffset OccurredAt,
    int? SupplementSequence = null) : IDomainEvent;

// The held prices are still the current ones, or are not; the order has not changed (ADR-420).
public sealed record OrderPriceHoldExtendedDomainEvent(
    OrderId OrderId,
    int Attempt,
    DateTimeOffset PriceHeldUntil,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderPricesMovedDomainEvent(
    OrderId OrderId,
    int Attempt,
    DateTimeOffset OccurredAt) : IDomainEvent;

// Attempt is the one an acceptance starts.
public sealed record OrderPriceProposedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    int Attempt,
    Money HeldTotal,
    Money Total,
    Money HeldAuthorisationAmount,
    Money AuthorisationAmount,
    IReadOnlyList<ProposedPriceSnapshot> Lines,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderPriceProposalClosedDomainEvent(
    OrderId OrderId,
    ProposalId ProposalId,
    ProposalState Outcome,
    DateTimeOffset OccurredAt,
    DateTimeOffset? ProposedAt = null) : IDomainEvent;

// ProposalId is what the customer accepted, or null where nobody was asked.
public sealed record OrderRepricedDomainEvent(
    OrderId OrderId,
    int Attempt,
    Money Total,
    Money AuthorisationAmount,
    OrderBreakdown Breakdown,
    IReadOnlyList<OrderLineSnapshot> Lines,
    DateTimeOffset PriceHeldUntil,
    Money PreviousTotal,
    ProposalId? ProposalId,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record PackingClaimLapsedDomainEvent(
    OrderId OrderId,
    DateTimeOffset ClaimedAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderStockConfirmedDomainEvent(
    OrderId OrderId,
    Money Total,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderShippedDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    TrackingNumber Tracking,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderCancelledDomainEvent(
    OrderId OrderId,
    CustomerId CustomerId,
    CancellationReason Reason,
    CancellationOrigin Origin,
    IReadOnlyList<Guid> ErasedUnder,
    DateTimeOffset OccurredAt,
    bool PriceHeld = false) : IDomainEvent;
```

Every one names the identifier `OrderId`, not `Id`. The projection in §6.6 reads
`e.OrderId` across every handler, so one record calling it something else would
break only that handler — the kind of divergence a positional `Raise(Id, …)`
call site hides completely.

Two rules these illustrate:

**Carry everything the contract needs.** `OrderConfirmedDomainEvent` holds
`Total`, `Lines`, `Breakdown` and `Charges` it makes no domain use of, because
`V2.OrderConfirmed` carries them and the mapper ([§9.3](09-messaging.md)) sees
only the event. An event missing a field its contract declares is a mapper that
cannot be written. **The rule reaches those fields and stops there** —
`ShippingAddress` on the same record is carried for a reason no contract
supplies, argued in the callout below.

**Snapshot, never alias.** `OrderLineSnapshot` exists because `Order.Lines` is a
read-only *view* over a live list of mutable entities. An event holding that
view would report whatever the aggregate looks like later, not what happened
when it was raised.

`Money`, `OrderId` and `ProductId` here would be forbidden in an integration
event (§9.1) — the mapper is where they are flattened to primitives.

> **`ShippingAddress` is on this record and on no contract, and the asymmetry
> is the point rather than an omission.** `V2.OrderConfirmed` carries no
> address at all
> ([ADR-035](adr/ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)),
> so §9.3's mapper no longer reads this field — and the mapper was its only
> reader outside the aggregate, which is exactly why the rule above stopped
> covering it. What covers it instead is the aggregate's own record:
> confirmation is the point at which an order commits to a destination, `Order`
> holds the `Address` it was placed with, and [§7.2](07-persistence.md) maps
> that address into `ordering.Orders` as a complex property. An event naming
> only the payment reference would state less than the transition decided.
>
> **A domain event may hold it because it never leaves the service.**
> [§11.7](11-identity-authorization.md) governs what travels between services,
> not what one service keeps about its own data — so the same value is
> unremarkable here and forbidden one mapper later, and nothing about the field
> changed between the two. **A field is not dead because no contract wants
> one**: the domain event and the contract are separate artefacts by design,
> and this record is where that separation is visible in both directions at
> once — `Total`, `Lines`, `Breakdown` and `Charges` carried for the contract,
> `ShippingAddress` carried for the domain alone.

Events accumulate on the aggregate. Raising one does not publish it, and the
two halves of what happens next are worth keeping apart, because [§7.5](07-persistence.md) is
normative about both and one of them is easy to state backwards:
`DomainEventDispatcher` runs **inside** the transaction, before `SaveChanges`,
and only **stages** outbox rows — it invokes no handler. Everything that
*reacts* runs after commit, driven by the outbox (ADR-018). "Dispatched" is the
staging; delivery is the dispatcher's job later.

**Domain events and integration events are different things** and conflating
them is one of the most consequential mistakes in this architecture:

| | Domain event | Integration event |
|---|---|---|
| Scope | Inside one service | Across services |
| Coupling | Free to change with the code | A published contract, versioned |
| Content | Rich domain types | Primitives and simple DTOs only |
| Delivery | In-process after commit, via the outbox's `Local` lane (§7.5) | Message broker, via the outbox's `Broker` lane |
| Naming | `*DomainEvent` suffix | Bare name, in a versioned namespace (§9.2) |
| Example | `OrderConfirmedDomainEvent` | `Common.Contracts.Service.V2.OrderConfirmed` |

A domain event may be translated into an integration event. Never publish a
domain event directly onto the bus — it exposes your internal model as a public
contract and you will not be able to refactor afterwards.

**They must not share a type name.** `OrderPlacedDomainEvent` and
`Common.Contracts.Service.V2.OrderPlaced` describe the same business fact in
two shapes — one carries `Money`, the other a `decimal` and a currency code —
and a single name for both makes the mapper in §9.3 read as an identity
function. Namespace versioning (ADR-012) distinguishes contract *versions*, not
contracts from domain events; the suffix does that. `ChapterRules.EventNames`
([§4.2](04-solution-structure.md)) refuses a domain event that has the name of
an integration event in `Common.Contracts`. It compares whole names, so it never
sees a missing suffix that no contract's name meets.

## 5.6 Repositories

Defined in Domain, implemented in Infrastructure. One per aggregate root. Two
kinds are defined in Application instead: those of a service with no Domain
project, and each holder's for `PersonalDataErasure`, whose type is
`Common.Domain`'s and not the holder's ([§11.7](11-identity-authorization.md)).

```csharp
namespace Service.Domain.Orders;

public interface IOrderRepository
{
    Task<Order?> GetAsync(OrderId id, CancellationToken ct);
    Task<Order?> GetByPaymentReferenceAsync(PaymentReference reference, CancellationToken ct);
    void Add(Order order);
}
```

There is no `Update` — the unit of work tracks changes — and no `GetAll`,
`Find(Expression<...>)` or `IQueryable`. A repository that returns `IQueryable`
lets callers build arbitrary queries against the domain model, which leaks
persistence concerns everywhere and makes the aggregate boundary unenforceable.
`ChapterRules.Repositories` ([§4.2](04-solution-structure.md)) refuses each of
them on an interface whose name ends `Repository`, and never sees one under
another name.

**Reads do not go through repositories.** Query handlers use Dapper directly
against read models (section 6.5). Repositories exist only to load aggregates
for the purpose of changing them. A record that is no aggregate root may have
one all the same where a command loads it whole to change it, as the reference
domain's carts have. An order changes the customer's in its own transaction
([ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)),
and a merge changes that one and deletes the visitor's in another
([ADR-350](adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)).
So have the snapshot a customer shares and the copy that comes back
([ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)).

## 5.7 Anti-patterns

| Anti-pattern | Why it fails | Instead |
|---|---|---|
| Anaemic domain model — entities of public setters, logic in services | The model enforces nothing; invariants scatter and drift | Behaviour on the aggregate; setters private |
| Aggregate referencing another aggregate by object | Loads half the database; transaction spans two consistency boundaries | Reference by typed ID |
| Huge aggregate (`Customer` owning all orders) | Every write locks everything; concurrency collapses | Split by invariant, not by "belongs to" |
| Repository per entity | Lets callers modify children outside the root | Repository per aggregate root only |
| Injecting `IEmailSender` into an aggregate | Domain now depends on infrastructure and cannot be unit tested | Raise a domain event; handle it outside |
| `DateTime.UtcNow` inside the domain | Non-deterministic tests, hidden dependency | Pass time in as a parameter |
| Domain exceptions used for validation of user input | Exceptions for control flow; poor error messages | Validate in the application layer; domain exceptions signal bugs |

`ChapterRules` ([§4.2](04-solution-structure.md)) holds the first two rows. `ChapterRules.Setters` refuses a setter that
is not private on any entity, `Entity.Id` of `Common.Domain`, which is protected, apart. `ChapterRules.References`
refuses another aggregate in a field, a property or a collection of an entity or of anything it holds. It never sees
one behind a member typed as `object`, as an interface or as a base type that is no aggregate root, and it lets a child
name its own root, the same aggregate.

The row on `DateTime.UtcNow` is held by the compiler, through the list [§5.4](#54-an-aggregate) names.

---

[← §4 Solution structure](04-solution-structure.md) · [Index](README.md) · [§6 CQRS →](06-cqrs.md)
