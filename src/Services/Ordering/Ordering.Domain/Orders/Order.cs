using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders.Events;

namespace Ordering.Domain.Orders;

/// <summary>§5.4's aggregate: no public setters, no public parameterless constructor, no persistence.</summary>
public sealed class Order : AggregateRoot<OrderId>
{
    private readonly List<OrderLine> _lines = [];

    public CustomerId CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public Address ShippingAddress { get; private set; } = null!;
    public DateTimeOffset PlacedAt { get; private set; }

    /// <summary>What the customer said at checkout of a product they did not order (ADR-334).</summary>
    public SubstitutionPolicy Substitution { get; private set; }

    /// <summary>The erasure requests the customer was already erased under when it was placed (ADR-099).</summary>
    public IReadOnlyList<Guid> ErasedUnder { get; private set; } = [];

    public IReadOnlyList<OrderLine> Lines => _lines.AsReadOnly();

    public Money Total => _lines.Aggregate(Money.Zero(_currency), (sum, line) => sum + line.LineTotal);

    // Null on an order older than the column, placed when every tolerance was zero (ADR-311), so the amount is the
    // sum at each line's bound, which no amendment moves (ADR-319); stored, since lines may follow it (ADR-315).
    private decimal? _authorisationAmount;

    /// <summary>The most the customer was told they may be charged: each line at its upper bound (ADR-315).</summary>
    public Money AuthorisationAmount =>
        _authorisationAmount is { } amount
            ? Money.Of(amount, _currency)
            : _lines.Aggregate(Money.Zero(_currency), (sum, line) => sum + line.UpperAmount);

    private decimal? _heldAmount;

    /// <summary>What Payments authorised for the order, which an amendment is judged against (ADR-315).</summary>
    /// <remarks>Null until confirmed; a confirmation older than the column was for the authorisation amount (ADR-311).
    /// </remarks>
    public Money? HeldAmount =>
        _heldAmount is { } held ? Money.Of(held, _currency)
        : Status is OrderStatus.Confirmed or OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Delivered
            ? AuthorisationAmount
            : null;

    /// <summary>Zero until an amendment changes the order, then one above the last (ADR-319, ADR-334).</summary>
    public int Revision { get; private set; }

    /// <summary>Every amendment applied, by its id, so a repeat however late changes nothing (ADR-319).</summary>
    public IReadOnlyList<Guid> Amendments { get; private set; } = [];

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
                l.Replaces))];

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

    public static Order Place(
        CustomerId customerId,
        Address shippingAddress,
        IEnumerable<(ProductId Product, string Unit, decimal Quantity, Money UnitPrice, decimal Tolerance)> items,
        string currency,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset now,
        SubstitutionPolicy substitution = SubstitutionPolicy.Ask)
    {
        // Of rather than a bare assignment: the order's currency is what every
        // line is checked against, so an unvalidated one would make AddLine's
        // comparison meaningless and Money.Zero(_currency) throw later, far
        // from the call that caused it.
        string normalised = Money.Zero(currency).Currency;

        var order = new Order(OrderId.New(), customerId, shippingAddress, normalised, now)
        {
            ErasedUnder = [.. erasedUnder.Distinct()],
            Substitution = substitution
        };

        Dictionary<ProductId, decimal> tolerances = [];
        foreach (var (product, unit, quantity, unitPrice, tolerance) in items)
        {
            if (tolerances.TryGetValue(product, out decimal held) && held != tolerance)
                throw new DomainException("A product cannot appear twice with different tolerances.");

            tolerances[product] = tolerance;
            order.AddLine(product, unit, quantity, unitPrice);
        }

        if (order._lines.Count == 0)
            throw new DomainException("An order must contain at least one line.");

        // From the merged quantity, as the checkout ceiling judges it, and fixed here (ADR-315).
        foreach (OrderLine line in order._lines)
            line.FixUpperBound(tolerances[line.ProductId]);

        order._authorisationAmount =
            order._lines.Aggregate(Money.Zero(normalised), (sum, line) => sum + line.UpperAmount).Amount;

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
                order.AuthorisationAmount));

        return order;
    }

    private void AddLine(ProductId product, string unit, decimal quantity, Money unitPrice)
    {
        EnsureLine(unit, quantity, unitPrice);

        OrderLine? existing = _lines.SingleOrDefault(l => l.ProductId == product);
        if (existing is not null)
        {
            // The merge keeps the price already held, so a second line at a
            // different one would silently reprice the first line's quantity
            // as well — a Total no consumer could derive from the request.
            if (existing.UnitPrice != unitPrice)
                throw new DomainException("A product cannot appear twice at different prices.");
            if (existing.Unit != unit)
                throw new DomainException("A product cannot appear twice in different units.");

            existing.IncreaseQuantity(quantity);
        }
        else
        {
            _lines.Add(OrderLine.For(product, unit, quantity, unitPrice));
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

    public void ConfirmStock(DateTimeOffset now)
    {
        EnsureStatus(OrderStatus.AwaitingStock);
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
        _heldAmount = (heldAmount is { } held ? Money.Of(held, _currency) : AuthorisationAmount).Amount;
        Status = OrderStatus.Confirmed;
        // Total and Lines are required by the V2.OrderConfirmed contract (§9.1, ADR-282);
        // the mapper has only the event to work from.
        Raise(
            new OrderConfirmedDomainEvent(
                Id, CustomerId, reference, ShippingAddress, Total, SnapshotLines(), ErasedUnder, now));
    }

    /// <summary>Holds a confirmed order for one packer, who may take it again to keep it (ADR-330).</summary>
    public void StartPacking(PackerId packer, DateTimeOffset now, TimeSpan claimTimeout)
    {
        EnsureStatus(OrderStatus.Confirmed);
        if (PackerAt(now, claimTimeout) is { } holder && holder != packer)
            throw new DomainException("Another packer holds the order.");

        _packingClaimedBy = packer;
        _packingClaimedAt = now;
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
        Status = OrderStatus.Packed;
        ReleasePacking();
        Raise(new OrderPackedDomainEvent(Id, Total, SnapshotLines(), ErasedUnder, now, Revision));
    }

    /// <summary>Moves the named lines to what was packed, and gives each product put in their place or beside them a
    /// line of its own, while the order is confirmed (ADR-319, ADR-334).</summary>
    /// <remarks>A line it does not name keeps its quantity, and one that changes nothing raises nothing (ADR-319).
    /// </remarks>
    public void Amend(
        Guid amendmentId,
        IReadOnlyList<(OrderLineId Line, decimal Quantity)> quantities,
        DateTimeOffset now,
        IReadOnlyList<OrderAddition>? added = null)
    {
        // Before the status: a repeat behind a later amendment, or behind the packing, must not undo it.
        if (Amendments.Contains(amendmentId))
            return;

        EnsureStatus(OrderStatus.Confirmed);

        added ??= [];
        if (added.Count > 0)
            EnsureSubstitutionAllowed();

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
            // Above it the customer has to agree first, which this order cannot yet ask (ADR-319).
            if (quantity > line.UpperBound)
                throw new DomainException("An amended quantity is at most the line's upper bound.");

            next[lineId] = quantity;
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

        Money total = added.Aggregate(
            _lines.Aggregate(Money.Zero(_currency), (sum, l) => sum + l.UnitPrice * next[l.Id]),
            (sum, a) => sum + a.UnitPrice * a.Quantity);
        if (total.Amount > HeldAmount!.Value.Amount)
            throw new DomainException("An amended total is at most the amount held.");

        Amendments = [.. Amendments, amendmentId];

        List<OrderLine> moved = [.. _lines.Where(l => next[l.Id] != l.Quantity)];
        if (moved.Count == 0 && added.Count == 0)
            return;

        foreach (OrderLine line in moved)
            line.Amend(next[line.Id]);

        _lines.AddRange(added.Select(OrderLine.Added));

        Revision++;
        Raise(new OrderAmendedDomainEvent(Id, Revision, Total, SnapshotLines(), now));
    }

    private void EnsureSubstitutionAllowed()
    {
        if (Substitution is SubstitutionPolicy.Refuse)
            throw new DomainException("The customer takes nothing they did not order.");
        // The customer has to be asked first, which this order cannot yet do (ADR-334).
        if (Substitution is not SubstitutionPolicy.Allow)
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

        Status = OrderStatus.Cancelled;
        ReleasePacking();
        Raise(new OrderCancelledDomainEvent(Id, CustomerId, reason, origin, ErasedUnder, now));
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
