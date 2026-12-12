using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>A line on an order: an entity reached only through <see cref="Order"/>, its invariants' owner.</summary>
/// <remarks>Its own key type, never <see cref="OrderId"/>, so a line cannot equal its order (§5.5).</remarks>
public sealed class OrderLine : Entity<OrderLineId>
{
    public ProductId ProductId { get; private set; }

    /// <summary>The product's unit as the price projection held it, a <c>UnitsOfMeasure</c> code (ADR-311).</summary>
    public string Unit { get; private set; } = null!;

    /// <summary>What the line holds now: <see cref="OrderedQuantity"/> until an amendment moves it (ADR-319).</summary>
    public decimal Quantity { get; private set; }
    public Money UnitPrice { get; private set; }

    // Null until the first amendment, which writes it: until then the line holds what was ordered (ADR-319).
    private decimal? _orderedQuantity;

    /// <summary>What the customer asked for, merged at placement and never moved by an amendment (ADR-319).</summary>
    public decimal OrderedQuantity => _orderedQuantity ?? Quantity;

    // Null on a line older than the column, placed when every tolerance was zero (ADR-311), so its bound is what
    // was ordered, which an amendment never moves (ADR-319).
    private decimal? _upperBound;

    /// <summary>The most this line may be packed as without asking the customer, fixed when it was placed or added
    /// (ADR-315, ADR-335).</summary>
    public decimal UpperBound => _upperBound ?? OrderedQuantity;

    /// <summary>Whether the customer has agreed to this much: up to the bound, or to what they accepted since.
    /// </summary>
    public bool Covers(decimal quantity) => quantity <= Math.Max(UpperBound, Quantity);

    /// <summary>The line this one was packed in place of; null for one that replaced none (ADR-334).
    /// </summary>
    public OrderLineId? Replaces { get; private set; }

    public Money LineTotal => UnitPrice * Quantity;

    /// <summary>What the line costs at its <see cref="UpperBound"/>: its share of the amount to authorise.</summary>
    public Money UpperAmount => UnitPrice * UpperBound;

    // EF Core materialisation only (§5.4).
    private OrderLine() { }

    private OrderLine(OrderLineId id, ProductId productId, string unit, decimal quantity, Money unitPrice)
    {
        Id = id;
        ProductId = productId;
        Unit = unit;
        Quantity = quantity;
        UnitPrice = unitPrice;
    }

    /// <summary>Internal: only <see cref="Order"/> creates a line, its quantity guarded by <c>EnsureLine</c>.</summary>
    internal static OrderLine For(ProductId productId, string unit, decimal quantity, Money unitPrice) =>
        new(OrderLineId.New(), productId, unit, quantity, unitPrice);

    /// <summary>A line the customer did not order, so it was ordered at zero; what was packed is its bound
    /// (ADR-334).</summary>
    internal static OrderLine Added(ProposedLine line, Money unitPrice) =>
        new(line.LineId, line.ProductId, line.Unit, line.Quantity, unitPrice)
        {
            _orderedQuantity = 0m,
            _upperBound = line.Quantity,
            Replaces = line.Replaces
        };

    internal void IncreaseQuantity(decimal by)
    {
        if (by <= 0)
            throw new DomainException("Quantity must be positive.");

        Quantity += by;
    }

    /// <summary>Internal: <see cref="Order.Amend"/> owns the bound, the places and the amount held.</summary>
    internal void Amend(decimal quantity)
    {
        _orderedQuantity ??= Quantity;
        Quantity = quantity;
    }

    /// <summary>Fixes the bound from the merged quantity at placement, so the line's later quantity cannot move it.
    /// </summary>
    internal void FixUpperBound(decimal tolerance)
    {
        if (tolerance is < 0m or > 1m)
            throw new DomainException("A quantity tolerance is a fraction from zero to one.");

        _upperBound = UnitsOfMeasure.UpperBound(Quantity, tolerance, Unit);
    }
}
