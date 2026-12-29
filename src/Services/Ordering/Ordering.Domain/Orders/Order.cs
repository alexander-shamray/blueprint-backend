using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders.Events;

namespace Ordering.Domain.Orders;

/// <summary>§5.4's aggregate: no public setters, no public parameterless constructor, no persistence.</summary>
public sealed class Order : AggregateRoot<OrderId>
{
    private readonly List<OrderLine> _lines = [];

    private readonly List<OrderCharge> _charges = [];

    private readonly List<AmendmentProposal> _proposals = [];

    private readonly List<PriceProposal> _priceProposals = [];

    public CustomerId CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public Address ShippingAddress { get; private set; } = null!;
    public DateTimeOffset PlacedAt { get; private set; }

    /// <summary>What the customer said at checkout of a product they did not order (ADR-334).</summary>
    public SubstitutionPolicy Substitution { get; private set; }

    /// <summary>The erasure requests the customer was already erased under when it was placed (ADR-099).</summary>
    public IReadOnlyList<Guid> ErasedUnder { get; private set; } = [];

    public IReadOnlyList<OrderLine> Lines => _lines.AsReadOnly();

    /// <summary>What the order costs beside its lines, one of a kind at most (ADR-339).</summary>
    public IReadOnlyList<OrderCharge> Charges => _charges.AsReadOnly();

    /// <summary>Every amendment the customer was asked about, at most one of them pending (ADR-335).</summary>
    public IReadOnlyList<AmendmentProposal> Proposals => _proposals.AsReadOnly();

    public AmendmentProposal? OpenProposal => _proposals.SingleOrDefault(p => p.State is ProposalState.Open);

    /// <summary>The one the order stands still for: open, or accepted and waiting for its payment (ADR-379).</summary>
    public AmendmentProposal? PendingProposal =>
        _proposals.SingleOrDefault(p => p.State is ProposalState.Open or ProposalState.AwaitingPayment);

    /// <summary>Every new price the customer was asked about while the order was unpaid, at most one of them open.
    /// </summary>
    public IReadOnlyList<PriceProposal> PriceProposals => _priceProposals.AsReadOnly();

    public PriceProposal? OpenPriceProposal =>
        _priceProposals.SingleOrDefault(p => p.State is ProposalState.Open);

    /// <summary>Whether a line's tax is part of its price, as the deployment's table said when the order was placed
    /// (ADR-337).</summary>
    public bool PricesIncludeTax { get; private set; } = true;

    /// <summary>The lines, before any discount and any tax added to them.</summary>
    public Money Subtotal => Sum(line => line.LineTotal);

    /// <summary>What is off the lines and the charges.</summary>
    public Money DiscountTotal => Sum(line => line.DiscountAmount) + SumCharges(charge => charge.DiscountAmount);

    /// <summary>The charges, before any discount.</summary>
    public Money ChargesTotal => SumCharges(charge => charge.Amount);

    /// <summary>Every line's and charge's tax, each rounded on its own.</summary>
    public Money TaxTotal => Sum(line => line.TaxAmount) + SumCharges(charge => charge.TaxAmount);

    /// <summary>What the order costs. Summed from what its parts store and never a column, which an amendment by a
    /// replica older than it would leave stale (ADR-337).</summary>
    public Money Total => Breakdown().Total();

    /// <summary>What it came to at the quantities it was placed with, which no amendment moves.</summary>
    private Money OrderedTotal => TotalAt(line => line.OrderedQuantity, line => line.UnitPrice);

    // Null on an order older than the column, placed when every tolerance was zero (ADR-311), so the amount is the
    // sum at each line's bound, which no amendment moves (ADR-319); stored, since lines may follow it (ADR-315).
    private decimal? _authorisationAmount;

    /// <summary>The most the customer was told they may be charged: each line at its upper bound, beside the charges
    /// (ADR-315, ADR-339).</summary>
    public Money AuthorisationAmount =>
        _authorisationAmount is { } amount
            ? Money.Of(amount, _currency)
            : Sum(line => line.UpperAmount);

    private decimal? _heldAmount;

    /// <summary>What Payments authorised for the order, each supplement applied included, less what a capture
    /// left or an amendment gave back after one; an amendment is judged against it (ADR-315, ADR-379, ADR-410).
    /// </summary>
    /// <remarks>Null until confirmed; a confirmation older than the column was for the authorisation amount (ADR-311).
    /// </remarks>
    public Money? HeldAmount =>
        _heldAmount is { } held ? Money.Of(held, _currency)
        : Status is OrderStatus.Confirmed or OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Delivered
            ? AuthorisationAmount
            : null;

    // Payments has taken money for the order, so it gives back what an amendment takes off (ADR-398).
    private bool _paymentCaptured;

    // What was kept of the first payment, once its capture is heard of (ADR-410).
    private decimal? _paymentKept;

    /// <summary>Zero until an amendment changes the order, then one above the last (ADR-319, ADR-334).</summary>
    public int Revision { get; private set; }

    /// <summary>Every amendment applied or put to the customer, by its id, so a repeat however late changes nothing
    /// (ADR-319, ADR-335).</summary>
    public IReadOnlyList<Guid> Amendments { get; private set; } = [];

    /// <summary>When the prices stop being held; null, as the two below are, where they are held to no time.
    /// </summary>
    public DateTimeOffset? PriceHeldUntil { get; private set; }

    /// <summary>How long a price is held for, as the rules said when the order was placed.</summary>
    public TimeSpan? PriceWindow { get; private set; }

    /// <summary>The latest a hold or a proposal may run to.</summary>
    public DateTimeOffset? PriceLimit { get; private set; }

    /// <summary>Which payment the customer is asked for: the first, until a new price is agreed.</summary>
    public int PaymentAttempt { get; private set; } = 1;

    private PackerId? _packingClaimedBy;

    private DateTimeOffset? _packingClaimedAt;

    /// <summary>Who holds the order for packing, or null where nobody does or the claim has lapsed (ADR-330).</summary>
    public PackerId? PackerAt(DateTimeOffset now, TimeSpan claimTimeout) =>
        _packingClaimedAt is { } since && now - since < claimTimeout ? _packingClaimedBy : null;

    /// <summary>An immutable copy of the lines for events, since <see cref="Lines"/> is a live view.</summary>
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

    private IReadOnlyList<OrderChargeSnapshot> SnapshotCharges() =>
        [.. _charges.Select(c =>
            new OrderChargeSnapshot(
                c.Id.Value,
                c.Amount,
                c.DiscountAmount,
                new LineTax(c.Tax.Category, c.Tax.Rate, c.TaxAmount)))];

    private OrderBreakdown Breakdown() => new(Subtotal, TaxTotal, PricesIncludeTax, DiscountTotal, ChargesTotal);

    /// <summary>What the order comes to with each line at that quantity and that price.</summary>
    private Money TotalAt(Func<OrderLine, decimal> quantity, Func<OrderLine, Money> unitPrice) =>
        OrderBreakdown
            .Of(
                _currency,
                PricesIncludeTax,
                _lines.Select(line =>
                {
                    Money price = unitPrice(line);
                    Money amount = price * quantity(line);
                    return (amount, line.DiscountOn(amount, price), line.Tax);
                }),
                _charges)
            .Total();

    private Money Sum(Func<OrderLine, Money> amount) =>
        _lines.Aggregate(Money.Zero(_currency), (sum, line) => sum + amount(line));

    private Money SumCharges(Func<OrderCharge, Money> amount) =>
        _charges.Aggregate(Money.Zero(_currency), (sum, charge) => sum + amount(charge));

    private readonly string _currency = null!;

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

    /// <summary>Under <paramref name="id"/> where its discounts were reserved for one already (ADR-352).</summary>
    /// <param name="paymentChannel">Said on the event and not kept here: Payments keeps it.</param>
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
        // line is checked against, so an unvalidated one would make AddLine's
        // comparison meaningless and Money.Zero(_currency) throw later, far
        // from the call that caused it.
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
        order.Discount(discounts ?? []);

        // From the merged quantity, as the checkout ceiling judges it, and fixed here (ADR-315).
        foreach (OrderLine line in order._lines)
        {
            line.FixUpperBound(tolerances[line.ProductId]);
            line.Reprice(pricesIncludeTax);
        }

        foreach (OrderCharge charge in order._charges)
            charge.ApplyTax(pricesIncludeTax);

        order._authorisationAmount = order.TotalAt(line => line.UpperBound, line => line.UnitPrice).Amount;

        if (hold is { Enabled: true })
            order.HoldPrices(hold, now);

        order.Status = OrderStatus.AwaitingStock;
        // Lines travel with the event: the integration contract needs them so
        // Inventory can reserve stock (§9.6), and a handler must not have to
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

    /// <summary>What the order would come to at <paramref name="prices"/>, which changes nothing: its quantities, tax
    /// rates, charges and discounts are the ones it was placed with.</summary>
    /// <param name="prices">The current ones in the order's currency; a line with none, or with one by another unit,
    /// keeps the price it holds.</param>
    /// <param name="pricesIncludeTax">Whether they do; under another rule than the order's none is comparable.</param>
    public PriceComparison Compare(IReadOnlyDictionary<ProductId, CurrentPrice> prices, bool pricesIncludeTax)
    {
        Dictionary<OrderLineId, Money> current = _lines.ToDictionary(
            line => line.Id,
            line => pricesIncludeTax == PricesIncludeTax
                && prices.TryGetValue(line.ProductId, out CurrentPrice? price)
                && price.Unit == line.Unit
                    ? Money.Of(price.UnitPrice, _currency)
                    : line.UnitPrice);

        Money total = TotalAt(line => line.Quantity, line => current[line.Id]);
        Money authorisation = TotalAt(line => line.UpperBound, line => current[line.Id]);

        return new PriceComparison(
            [
                .. _lines
                    .Where(line => current[line.Id] != line.UnitPrice)
                    .Select(line => (line.Id, line.UnitPrice.Amount, current[line.Id].Amount))
            ],
            total,
            authorisation,
            total.Amount > Total.Amount || authorisation.Amount > AuthorisationAmount.Amount);
    }

    /// <summary>The prices' time is up: they are held for longer where they are still the current ones, and are said
    /// to have moved where they are not.</summary>
    /// <remarks>The deadline is not read: a clock behind the broker's would leave the order waiting for good
    /// (ADR-335).</remarks>
    /// <param name="attempt">The payment attempt the time was for; another changes nothing.</param>
    public void CheckHeldPrices(int attempt, PriceComparison comparison, DateTimeOffset now)
    {
        if (!IsHeldFor(attempt) || OpenPriceProposal is not null)
            return;

        if (comparison.Changed.Count > 0)
        {
            Raise(new OrderPricesMovedDomainEvent(Id, attempt, now));
            return;
        }

        if (PriceHoldTimes.Extension(now, PriceWindow!.Value, PriceLimit!.Value) is not { } until)
        {
            Cancel(CancellationReason.PaymentTimeout, CancellationOrigin.Workflow, now);
            return;
        }

        PriceHeldUntil = until;
        Raise(new OrderPriceHoldExtendedDomainEvent(Id, attempt, until, now));
    }

    /// <summary>The payment at the held prices has ended, so the order takes the current ones where it costs no more,
    /// and otherwise puts them to its customer.</summary>
    /// <param name="attempt">The payment attempt they are for, one above the order's; another changes nothing.</param>
    /// <param name="ceiling">What no order may come to: past it there is nothing to ask.</param>
    public void Reprice(
        int attempt,
        PriceComparison comparison,
        TimeSpan consentTimeout,
        decimal ceiling,
        DateTimeOffset now)
    {
        if (!IsHeldFor(attempt - 1) || OpenPriceProposal is not null)
            return;

        if (!comparison.Rises)
        {
            if (PriceHoldTimes.NewWindow(now, PriceWindow!.Value, PriceLimit!.Value) is { } heldUntil)
                TakePrices(comparison.Changed.Select(c => (c.Line, c.Current)), heldUntil, null, now);
            else
                Cancel(CancellationReason.PaymentTimeout, CancellationOrigin.Workflow, now);
            return;
        }

        if (comparison.Total.Amount >= ceiling || comparison.AuthorisationAmount.Amount >= ceiling)
        {
            Cancel(CancellationReason.PriceDeclined, CancellationOrigin.Workflow, now);
            return;
        }

        if (PriceHoldTimes.Proposal(now, consentTimeout, PriceLimit!.Value) is not { } expiresAt)
        {
            Cancel(CancellationReason.PaymentTimeout, CancellationOrigin.Workflow, now);
            return;
        }

        var proposal = new PriceProposal(attempt, comparison, now, expiresAt);
        _priceProposals.Add(proposal);
        Raise(
            new OrderPriceProposedDomainEvent(
                Id,
                proposal.Id,
                attempt,
                Total,
                comparison.Total,
                AuthorisationAmount,
                comparison.AuthorisationAmount,
                [
                    .. proposal.Lines.Select(p => new ProposedPriceSnapshot(
                        p.LineId,
                        _lines.Single(l => l.Id == p.LineId).ProductId,
                        Money.Of(p.HeldUnitPrice, _currency),
                        Money.Of(p.UnitPrice, _currency)))
                ],
                expiresAt,
                now));
    }

    /// <summary>The wait for a new price ran out, unanswered or with nobody asked, and the order with it.</summary>
    /// <remarks>The proposal's deadline is not read again, as <see cref="ExpireProposal"/> does not.</remarks>
    /// <param name="attempt">The payment attempt that ended; an answer already given has begun the next, and then this
    /// changes nothing.</param>
    public void ExpirePriceWait(int attempt, DateTimeOffset now)
    {
        if (!IsHeldFor(attempt))
            return;

        if (OpenPriceProposal is not { } proposal)
        {
            Cancel(CancellationReason.PaymentTimeout, CancellationOrigin.Workflow, now);
            return;
        }

        Close(proposal, ProposalState.Expired, now);
        Cancel(CancellationReason.PriceUnanswered, CancellationOrigin.Workflow, now);
    }

    /// <summary>The customer's yes, which gives the order the prices they were shown, whatever is current by now.
    /// </summary>
    /// <remarks>Said again it changes nothing, as with <see cref="AcceptProposal"/>.</remarks>
    public void AcceptPrice(ProposalId id, DateTimeOffset now)
    {
        if (Unanswered(id, ProposalState.Accepted, now) is not { } proposal)
            return;

        // Never out of time: a proposal ends while the shortest window is left (PriceHoldTimes).
        DateTimeOffset heldUntil = PriceHoldTimes.NewWindow(now, PriceWindow!.Value, PriceLimit!.Value)!.Value;
        Close(proposal, ProposalState.Accepted, now);
        TakePrices(proposal.Lines.Select(l => (l.LineId, l.UnitPrice)), heldUntil, id, now);
    }

    /// <summary>The customer's no, which ends the order.</summary>
    /// <remarks>Said again it changes nothing. <see cref="CancellationOrigin.Workflow"/>, since the customer answered
    /// a question of its own and asked for nothing.</remarks>
    public void DeclinePrice(ProposalId id, DateTimeOffset now)
    {
        if (Unanswered(id, ProposalState.Declined, now) is not { } proposal)
            return;

        Close(proposal, ProposalState.Declined, now);
        Cancel(CancellationReason.PriceDeclined, CancellationOrigin.Workflow, now);
    }

    private bool IsHeldFor(int attempt) =>
        Status is OrderStatus.AwaitingPayment && PriceHeldUntil is not null && PaymentAttempt == attempt;

    /// <summary>The proposal while it can be answered, or null where it was given this very answer.</summary>
    /// <exception cref="DomainException">It ended another way, or its time has passed.</exception>
    private PriceProposal? Unanswered(ProposalId id, ProposalState answer, DateTimeOffset now)
    {
        PriceProposal proposal = _priceProposals.SingleOrDefault(p => p.Id == id) ?? throw NotOpen();
        if (proposal.State == answer)
            return null;
        if (proposal.State is not ProposalState.Open)
            throw NotOpen();
        // Not left to the wait's own end, which the broker may deliver late.
        if (now >= proposal.ExpiresAt)
            throw new DomainException("The proposal has expired.");

        return proposal;
    }

    private void Close(PriceProposal proposal, ProposalState outcome, DateTimeOffset now)
    {
        proposal.Close(outcome, now);
        Raise(new OrderPriceProposalClosedDomainEvent(Id, proposal.Id, outcome, now, proposal.ProposedAt));
    }

    /// <summary>Gives the named lines their new prices and begins the payment attempt they are for.</summary>
    /// <remarks>Even where none is named: the last attempt has ended, so another has to begin. The revision stays,
    /// since it counts amendments (ADR-319).</remarks>
    private void TakePrices(
        IEnumerable<(OrderLineId Line, decimal UnitPrice)> prices,
        DateTimeOffset heldUntil,
        ProposalId? accepted,
        DateTimeOffset now)
    {
        Money previous = Total;
        foreach (var (line, unitPrice) in prices)
            _lines.Single(l => l.Id == line).Reprice(Money.Of(unitPrice, _currency), PricesIncludeTax);

        _authorisationAmount = TotalAt(line => line.UpperBound, line => line.UnitPrice).Amount;
        PaymentAttempt++;
        PriceHeldUntil = heldUntil;
        Raise(
            new OrderRepricedDomainEvent(
                Id,
                PaymentAttempt,
                Total,
                AuthorisationAmount,
                Breakdown(),
                SnapshotLines(),
                heldUntil,
                previous,
                accepted,
                now));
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

    private void AddCharge(ChargeItem item)
    {
        if (item.Amount.Currency != _currency)
            throw new DomainException("All charges must share the order currency.");
        // A discount and a receipt name a charge by its kind (ADR-339).
        if (_charges.Any(c => c.Id == item.Kind))
            throw new DomainException("An order has one charge of a kind at most.");

        _charges.Add(new OrderCharge(item));
    }

    /// <summary>Takes each discount off what it names, then those that name nothing off the lines in proportion to
    /// what is left of them, so that every line states its own (ADR-339).</summary>
    private void Discount(IReadOnlyList<DiscountItem> discounts)
    {
        foreach (DiscountItem discount in discounts)
        {
            if (!OpenCode.Is(discount.Code))
                throw new DomainException("A discount's code is lower-case ASCII letters, digits and hyphens.");
            if (discount.Amount.Currency != _currency)
                throw new DomainException("All discounts must share the order currency.");
            if (discount.Amount.Amount == 0)
                throw new DomainException("A discount is a positive amount.");

            switch (discount)
            {
                case { Product: not null, Charge: not null }:
                    throw new DomainException("A discount is off one line, one charge or the order.");
                case { Product: { } product }:
                    (_lines.SingleOrDefault(l => l.ProductId == product)
                        ?? throw new DomainException("A discount names a product the order does not have."))
                        .Discount(discount.Code, discount.Amount);
                    break;
                case { Charge: { } kind }:
                    (_charges.SingleOrDefault(c => c.Id == kind)
                        ?? throw new DomainException("A discount names a charge the order does not have."))
                        .Discount(discount.Code, discount.Amount);
                    break;
            }
        }

        foreach (DiscountItem discount in discounts.Where(d => d is { Product: null, Charge: null }))
        {
            IReadOnlyList<Money> shares =
                ProRata.Allocate(discount.Amount, [.. _lines.Select(l => l.LeftToDiscount)]);
            foreach (var (line, share) in _lines.Zip(shares).Where(pair => pair.Second.Amount > 0))
                line.Discount(discount.Code, share);
        }
    }

    /// <summary>What every new line is held to, at placement and in an amendment alike.</summary>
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

    /// <param name="now">The instant the reservation was recorded.</param>
    /// <param name="heldAt">Where Inventory holds each product; null from one that did not say (ADR-358).</param>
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

    /// <param name="reference">The payment's reference at its provider.</param>
    /// <param name="now">The instant of the confirmation.</param>
    /// <param name="heldAmount">What Payments authorised; null from a saga older than the member, which asked for
    /// the authorisation amount (ADR-315).</param>
    public void ConfirmPayment(PaymentReference reference, DateTimeOffset now, decimal? heldAmount = null)
    {
        EnsureStatus(OrderStatus.AwaitingPayment);
        // The attempt at the old price has ended, and the next begins with the answer.
        if (OpenPriceProposal is not null)
            throw new DomainException("A new price is waiting for the customer's answer.");
        _heldAmount = (heldAmount is { } held ? Money.Of(held, _currency) : AuthorisationAmount).Amount;
        Status = OrderStatus.Confirmed;
        // A channel that charges in one step may have reported its capture already.
        LowerHeld();
        // Total and Lines are required by the V2.OrderConfirmed contract (§9.1, ADR-282);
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

    /// <summary>Holds a confirmed order for one packer, who may take it again to keep it (ADR-330).</summary>
    public void StartPacking(PackerId packer, DateTimeOffset now, TimeSpan claimTimeout)
    {
        EnsureStatus(OrderStatus.Confirmed);
        if (PackerAt(now, claimTimeout) is { } holder && holder != packer)
            throw new DomainException("Another packer holds the order.");

        if (_packingClaimedAt is { } lapsed && PackerAt(now, claimTimeout) is null)
            Raise(new PackingClaimLapsedDomainEvent(Id, lapsed, now));

        _packingClaimedBy = packer;
        _packingClaimedAt = now;
    }

    /// <summary>Which batches a line is packed from, in place of what was said before; it is no amendment, so it
    /// moves no quantity and raises nothing (ADR-359).</summary>
    public void SetBatches(OrderLineId lineId, IReadOnlyList<LineBatch> batches)
    {
        EnsureStatus(OrderStatus.Confirmed);
        OrderLine line = _lines.SingleOrDefault(l => l.Id == lineId)
            ?? throw new DomainException("The order does not have that line.");
        line.TakeFrom(batches);
    }

    /// <summary>Gives the order up to whoever takes it next; nobody holds it once its content is final.</summary>
    public void ReleasePacking()
    {
        _packingClaimedBy = null;
        _packingClaimedAt = null;
    }

    /// <summary>Ends the time the order's content may change, and despatch waits on it (ADR-314).</summary>
    /// <remarks>Convergent, so a repeated command, or one behind the despatch, changes nothing (ADR-314).</remarks>
    public void MarkPacked(DateTimeOffset now)
    {
        if (Status is OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Delivered)
            return;

        EnsureStatus(OrderStatus.Confirmed);
        EnsureNoPendingProposal();
        Status = OrderStatus.Packed;
        ReleasePacking();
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
                PaidSupplements()));
    }

    // One that closed unpaid or withdrawn is no part of the order, whatever its payment took meanwhile (ADR-411).
    private List<int> PaidSupplements() =>
    [
        .. _proposals
            .Where(p => p.State is ProposalState.Accepted)
            .Select(p => p.SupplementSequence)
            .OfType<int>()
            .Order()
    ];

    /// <summary>Whether the customer has to agree to an amendment first: one that puts a product on the order under
    /// <see cref="SubstitutionPolicy.Ask"/>, takes a line past what they have agreed to (ADR-335), or comes to more
    /// than the amount held (ADR-379).</summary>
    /// <exception cref="DomainException">It breaks a rule their consent does not lift.</exception>
    public bool NeedsConsent(
        IReadOnlyList<(OrderLineId Line, decimal Quantity)> quantities,
        IReadOnlyList<OrderAddition> added) =>
        (added.Count > 0 && Substitution is SubstitutionPolicy.Ask)
        || quantities.Any(q => _lines.Any(l => l.Id == q.Line && !l.Covers(q.Quantity)))
        || IsAboveHeld(Plan(quantities, added, [], consented: true, mayExceedHeld: true).Breakdown.Total());

    /// <summary>Moves the named lines to what was packed, and gives each product put in their place or beside them a
    /// line of its own, while the order is confirmed (ADR-319, ADR-334).</summary>
    /// <remarks>A line it does not name keeps its quantity, and one that changes nothing raises nothing (ADR-319).
    /// </remarks>
    /// <param name="moves">The lines now filled from another location, which no policy judges (ADR-381).</param>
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

        (IReadOnlyList<ProposedLine> changes, _) =
            Plan(quantities, added ?? [], moves ?? [], consented: false, mayExceedHeld: false);

        Amendments = [.. Amendments, amendmentId];
        Apply(changes, now);
    }

    /// <summary>Puts an amendment to the customer instead of applying it: the lines and the total stay as they are
    /// until they accept (ADR-335).</summary>
    /// <param name="mayExceedHeld">Whether it may come to more than the amount held, the customer paying the rest once
    /// they accept (ADR-379).</param>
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
        Money total = breakdown.Total();

        Amendments = [.. Amendments, amendmentId];

        var proposal = new AmendmentProposal(
            new ProposalId(amendmentId),
            changes,
            total.Amount,
            now,
            now + consentTimeout);
        _proposals.Add(proposal);

        Raise(
            new OrderAmendmentProposedDomainEvent(
                Id,
                proposal.Id,
                total,
                HeldAmount!.Value,
                SnapshotProposal(changes),
                proposal.ExpiresAt,
                now,
                breakdown,
                SnapshotCharges()));
    }

    /// <summary>The customer's yes, which applies what they were shown and nothing else (ADR-335), or asks for the
    /// payment it needs first (ADR-379).</summary>
    /// <param name="paymentTimeout">How long that payment is waited for.</param>
    public void AcceptProposal(ProposalId id, DateTimeOffset now, TimeSpan paymentTimeout)
    {
        AmendmentProposal proposal = OpenProposalOf(id);
        // Not left to the timer, which the broker may deliver late.
        if (now >= proposal.ExpiresAt)
            throw new DomainException("The proposal has expired.");
        EnsureStatus(OrderStatus.Confirmed);

        Money total = Money.Of(proposal.Total, _currency);
        Supplement? supplement = null;
        if (IsAboveHeld(total))
        {
            supplement = new Supplement(
                1 + _proposals.Max(p => p.SupplementSequence ?? 0),
                total - HeldAmount!.Value,
                now + paymentTimeout);
            proposal.AwaitPayment(supplement.Amount.Amount, supplement.Sequence, now, supplement.ExpiresAt);
        }
        else
        {
            proposal.Accept(now);
        }

        Raise(new OrderAmendmentAcceptedDomainEvent(Id, id, total, now, supplement, proposal.ProposedAt));
        if (supplement is null)
            Apply(proposal.Lines, now);
    }

    /// <summary>The supplement is paid, so its amendment is applied and it is held beside the rest (ADR-379).</summary>
    /// <remarks>A verdict on one no longer waited for changes nothing: the proposal's end already told Payments to
    /// give the money back (ADR-372).</remarks>
    public void ApplySupplement(int sequence, DateTimeOffset now)
    {
        if (AwaitingSupplement(sequence) is not { } proposal)
            return;

        EnsureStatus(OrderStatus.Confirmed);
        _heldAmount = (HeldAmount!.Value + Money.Of(proposal.SupplementAmount!.Value, _currency)).Amount;
        proposal.Close(ProposalState.Accepted, now);
        Apply(proposal.Lines, now, sequence);
    }

    /// <summary>The supplement was declined, or its time ran out; the order stays as it was (ADR-379).</summary>
    public void CloseUnpaid(int sequence, DateTimeOffset now)
    {
        if (AwaitingSupplement(sequence) is { } proposal)
            Close(proposal, ProposalState.Unpaid, now);
    }

    /// <summary>Payments took one of the order's payments, a supplement's included, so from here on what an amendment
    /// takes off is given back and is no longer held.</summary>
    /// <param name="sequence">Which supplement it was, or zero for the order's first payment (ADR-372).</param>
    /// <param name="kept">What was taken, less what goes back at once.</param>
    /// <remarks>Convergent, and nothing once the order is packed, since no amendment follows (ADR-398).</remarks>
    public void RecordCapture(int sequence, decimal kept)
    {
        if (Status is not (OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment or OrderStatus.Confirmed))
            return;

        _paymentCaptured = true;
        // A supplement's sum decides nothing: applying it amends the order, which then holds its total (ADR-410).
        if (sequence == 0)
            _paymentKept = kept;

        LowerHeld();
    }

    /// <summary>Brings the amount held down to the total once the order is amended, since Payments gives the rest
    /// back, and before the first amendment to what was kept of the payment.</summary>
    /// <remarks>Not while a supplement is waited for, whose amount was computed from the sum held then (ADR-398), and
    /// never below the total, or an amendment that raises nothing would need a payment (ADR-410).</remarks>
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

    private AmendmentProposal? AwaitingSupplement(int sequence) =>
        PendingProposal is { State: ProposalState.AwaitingPayment } proposal && proposal.SupplementSequence == sequence
            ? proposal
            : null;

    private bool IsAboveHeld(Money total) => total.Amount > HeldAmount!.Value.Amount;

    public void DeclineProposal(ProposalId id, DateTimeOffset now) =>
        Close(OpenProposalOf(id), ProposalState.Declined, now);

    /// <summary>The packer's change of mind, which frees the order for another amendment (ADR-335), while its payment
    /// is waited for as well (ADR-379).</summary>
    public void WithdrawProposal(ProposalId id, DateTimeOffset now) =>
        Close(
            PendingProposal is { } proposal && proposal.Id == id ? proposal : throw NotOpen(),
            ProposalState.Withdrawn,
            now);

    /// <summary>The timer's word that nobody answered; one that finds the proposal closed changes nothing.</summary>
    /// <remarks>The deadline is not read again: a clock behind the broker's would leave it open for good (ADR-335).
    /// </remarks>
    public void ExpireProposal(ProposalId id, DateTimeOffset now)
    {
        if (OpenProposal is { } proposal && proposal.Id == id)
            Close(proposal, ProposalState.Expired, now);
    }

    private void Close(AmendmentProposal proposal, ProposalState outcome, DateTimeOffset now)
    {
        proposal.Close(outcome, now);
        LowerHeld();
        Raise(new OrderAmendmentClosedDomainEvent(Id, proposal.Id, outcome, now, proposal.SupplementSequence));
    }

    private AmendmentProposal OpenProposalOf(ProposalId id) =>
        OpenProposal is { } proposal && proposal.Id == id
            ? proposal
            : throw NotOpen();

    private static DomainException NotOpen() => new("The proposal is not open.");

    private void EnsureNoPendingProposal()
    {
        if (PendingProposal is not null)
            throw new DomainException("A proposal is waiting for the customer's answer or payment.");
    }

    /// <summary>The lines an amendment would leave changed and what it would come to, or a refusal.</summary>
    /// <param name="consented">Whether the customer is to be asked, so what they would be asked about passes.</param>
    /// <param name="mayExceedHeld">Whether they may be asked to pay above the amount held (ADR-379).</param>
    private (IReadOnlyList<ProposedLine> Changes, OrderBreakdown Breakdown) Plan(
        IReadOnlyList<(OrderLineId Line, decimal Quantity)> quantities,
        IReadOnlyList<OrderAddition> added,
        IReadOnlyList<(OrderLineId Line, LocationId To)> moves,
        bool consented,
        bool mayExceedHeld)
    {
        EnsureStatus(OrderStatus.Confirmed);
        // What the customer is looking at states the lines and the total as they stand.
        EnsureNoPendingProposal();

        if (added.Count > 0)
            EnsureSubstitutionAllowed(consented);

        Dictionary<OrderLineId, decimal> next = _lines.ToDictionary(l => l.Id, l => l.Quantity);
        HashSet<OrderLineId> named = [];
        foreach (var (lineId, quantity) in quantities)
        {
            OrderLine line = _lines.SingleOrDefault(l => l.Id == lineId)
                ?? throw new DomainException("An amendment names a line the order does not have.");
            if (!named.Add(lineId))
                throw new DomainException("An amendment names a line twice.");
            if (quantity < 0)
                throw new DomainException("An amended quantity is zero or more.");
            if (UnitsOfMeasure.DecimalPlacesOf(line.Unit) is not { } places
                || decimal.Round(quantity, places) != quantity)
                throw new DomainException("A quantity has no more decimal places than its unit allows.");
            if (!consented && !line.Covers(quantity))
                throw new DomainException("An amended quantity is at most the line's upper bound.");

            next[lineId] = quantity;
        }

        Dictionary<OrderLineId, LocationId> movesTo = [];
        foreach (var (lineId, to) in moves)
        {
            OrderLine line = _lines.SingleOrDefault(l => l.Id == lineId)
                ?? throw new DomainException("An amendment names a line the order does not have.");
            if (line.Location == to)
                continue;
            // Inventory takes goods a line did not hold as packed, short or not, and would not say it could not
            // (ADR-320).
            if (line.Quantity == 0 || next[lineId] == 0)
                throw new DomainException("A line that holds nothing does not change location.");

            movesTo[lineId] = to;
        }

        foreach (OrderAddition addition in added)
        {
            EnsureLine(addition.Unit, addition.Quantity, addition.UnitPrice);
            // As the order stood before this amendment, or one zeroing the line too would pass its bound and price.
            if (_lines.Any(l => l.ProductId == addition.Product && l.Quantity > 0))
                throw new DomainException("A product the order already holds is amended on its own line.");

            if (addition.Replaces is not { } replaced)
                continue;
            if (!next.ContainsKey(replaced))
                throw new DomainException("An amendment names a line the order does not have.");
            if (!named.Add(replaced))
                throw new DomainException("An amendment names a line twice.");

            next[replaced] = 0m;
        }

        ProductId[] held =
        [
            .. _lines.Where(l => next[l.Id] > 0).Select(l => l.ProductId),
            .. added.Select(a => a.Product)
        ];
        if (held.Length == 0)
            throw new DomainException("An amendment that leaves every line at zero is a cancellation.");
        if (held.Distinct().Count() != held.Length)
            throw new DomainException("A product is on one line with a quantity at a time.");

        OrderBreakdown breakdown = OrderBreakdown.Of(
            _currency,
            PricesIncludeTax,
            [
                .. _lines.Select(l =>
                    (l.UnitPrice * next[l.Id], l.DiscountOn(l.UnitPrice * next[l.Id]), l.Tax)),
                .. added.Select(a => (a.UnitPrice * a.Quantity, Money.Zero(_currency), a.Tax ?? TaxRate.None))
            ],
            _charges);
        if (!mayExceedHeld && IsAboveHeld(breakdown.Total()))
            throw new DomainException("An amended total is at most the amount held.");

        return (
            [
                .. _lines
                    .Where(l => next[l.Id] != l.Quantity || movesTo.ContainsKey(l.Id))
                    .Select(l => new ProposedLine(
                        l.Id,
                        l.ProductId,
                        l.Unit,
                        next[l.Id],
                        l.UnitPrice.Amount,
                        l.Replaces,
                        l.ProductName,
                        l.Tax,
                        l.Location,
                        movesTo.TryGetValue(l.Id, out LocationId to) ? to : null)),
                .. added.Select(a => new ProposedLine(
                    OrderLineId.New(),
                    a.Product,
                    a.Unit,
                    a.Quantity,
                    a.UnitPrice.Amount,
                    a.Replaces,
                    a.ProductName,
                    a.Tax,
                    LocationOf(a)))
            ],
            breakdown);
    }

    /// <summary>Where an added product was taken from: only a place Inventory already holds this order, so that the
    /// stock can follow it there (ADR-358).</summary>
    private LocationId? LocationOf(OrderAddition addition)
    {
        if (_lines.SingleOrDefault(l => l.Id == addition.Replaces)?.Location is { } replaced)
        {
            return addition.Location is null || addition.Location == replaced
                ? replaced
                : throw new DomainException("A replacement is taken from the location of the line it replaces.");
        }

        List<LocationId> filledFrom = [.. _lines.Select(l => l.Location).OfType<LocationId>().Distinct()];
        if (addition.Location is { } named)
        {
            return filledFrom.Contains(named)
                ? named
                : throw new DomainException("An addition is taken from a location the order is filled from.");
        }

        return filledFrom.Count switch
        {
            0 => null,
            1 => filledFrom[0],
            _ => throw new DomainException("An addition names its location where the order is filled from several.")
        };
    }

    private void Apply(IReadOnlyList<ProposedLine> changes, DateTimeOffset now, int? supplement = null)
    {
        if (changes.Count == 0)
            return;

        foreach (ProposedLine change in changes)
        {
            OrderLine? line = _lines.SingleOrDefault(l => l.Id == change.LineId);
            if (line is null)
                _lines.Add(line = OrderLine.Added(change, Money.Of(change.UnitPrice, _currency)));
            else
                line.Amend(change.Quantity);

            if (change.MovesTo is { } to)
                line.HoldAt(to);
            line.Reprice(PricesIncludeTax);
        }

        Revise(now, supplement);
    }

    /// <summary>Puts each line Inventory could not hold where an amendment said back to where it is held, so that the
    /// order says where its goods are taken from (ADR-381).</summary>
    /// <param name="revision">The one Inventory answered: it is asked again at each later one, and its answer to that
    /// is the one that holds (ADR-381).</param>
    public void ReturnMoved(
        int revision,
        IReadOnlyList<(ProductId Product, LocationId Asked, LocationId HeldAt)> unmoved,
        DateTimeOffset now)
    {
        EnsureStatus(OrderStatus.Confirmed);
        if (revision < Revision)
            return;

        Dictionary<LocationId, LocationId> returned = [];
        foreach (var (product, asked, heldAt) in unmoved)
        {
            if (_lines.SingleOrDefault(l => l.ProductId == product && l.Quantity > 0) is not { } line
                || line.Location != asked)
                continue;

            line.HoldAt(heldAt);
            returned.TryAdd(asked, heldAt);
        }

        if (returned.Count == 0)
            return;

        RelocateAdditions(returned);
        Revise(now);
    }

    /// <summary>Has what a pending proposal adds follow the lines it was to be taken beside, by
    /// <see cref="LocationOf"/>'s rule.</summary>
    private void RelocateAdditions(Dictionary<LocationId, LocationId> returned)
    {
        PendingProposal?.Relocate(
            [
                .. PendingProposal.Lines.Select(
                    l => _lines.Any(held => held.Id == l.LineId) ? l : l with { Location = Relocated(l) })
            ]);

        LocationId? Relocated(ProposedLine added) =>
            _lines.SingleOrDefault(l => l.Id == added.Replaces)?.Location is { } replaced ? replaced
            : added.Location is { } at && _lines.All(l => l.Location != at) ? returned.GetValueOrDefault(at, at)
            : added.Location;
    }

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
                OrderedTotal));
    }

    /// <summary>Every line as the order would hold it, beside what it holds now.</summary>
    private IReadOnlyList<ProposedLineSnapshot> SnapshotProposal(IReadOnlyList<ProposedLine> changes) =>
    [
        .. _lines.Select(l =>
        {
            decimal quantity = changes.SingleOrDefault(c => c.LineId == l.Id)?.Quantity ?? l.Quantity;
            Money amount = l.UnitPrice * quantity;
            Money discount = l.DiscountOn(amount);
            return new ProposedLineSnapshot(
                l.Id,
                l.ProductId,
                l.Unit,
                l.Quantity,
                quantity,
                l.UnitPrice,
                l.Replaces,
                l.ProductName,
                TaxedAt(l.Tax, amount - discount),
                discount);
        }),
        .. changes
            .Where(c => _lines.All(l => l.Id != c.LineId))
            .Select(c => new ProposedLineSnapshot(
                c.LineId,
                c.ProductId,
                c.Unit,
                0m,
                c.Quantity,
                Money.Of(c.UnitPrice, _currency),
                c.Replaces,
                c.ProductName,
                TaxedAt(c.Tax ?? TaxRate.None, Money.Of(c.UnitPrice, _currency) * c.Quantity),
                Money.Zero(_currency)))
    ];

    private LineTax TaxedAt(TaxRate tax, Money amount) =>
        new(tax.Category, tax.Rate, tax.On(amount, PricesIncludeTax));

    private void EnsureSubstitutionAllowed(bool consented)
    {
        if (Substitution is SubstitutionPolicy.Refuse)
            throw new DomainException("The customer takes nothing they did not order.");
        if (!consented && Substitution is not SubstitutionPolicy.Allow)
            throw new DomainException("The customer is asked before a product is replaced or added.");
    }

    public void MarkShipped(TrackingNumber tracking, DateTimeOffset now)
    {
        EnsureStatus(OrderStatus.Packed);
        Status = OrderStatus.Shipped;
        Raise(new OrderShippedDomainEvent(Id, CustomerId, tracking, now));
    }

    // Origin is recorded, never checked: no invariant here turns on who asked,
    // and §11.4 has already decided whether this caller may. It travels because
    // §9.6's saga has to tell its own echo from a cancellation somebody else
    // caused, and Reason cannot answer that (§9.6, ADR-087).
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

    /// <summary>Ends an order nothing of which was found, while <see cref="Amend"/> could still change it (ADR-394).
    /// </summary>
    /// <remarks>Convergent, so a repeated command, or one behind another cancellation, changes nothing (ADR-394).
    /// </remarks>
    public void CancelUnfilled(DateTimeOffset now)
    {
        if (Status is OrderStatus.Cancelled)
            return;

        EnsureStatus(OrderStatus.Confirmed);
        EnsureNoPendingProposal();
        // The workflow's origin, or its buyer would read a bare cancelled (E.6.10, ADR-394).
        Cancel(CancellationReason.OutOfStock, CancellationOrigin.Workflow, now);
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
