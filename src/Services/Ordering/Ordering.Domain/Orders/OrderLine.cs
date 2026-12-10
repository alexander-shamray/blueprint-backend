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

    public decimal Quantity { get; private set; }
    public Money UnitPrice { get; private set; }

    // Null on a line older than the column, placed when every tolerance was zero (ADR-311), so its bound is its own.
    private decimal? _upperBound;

    /// <summary>The most this line may be packed as, fixed when it was placed (ADR-315).</summary>
    public decimal UpperBound => _upperBound ?? Quantity;

    public Money LineTotal => UnitPrice * Quantity;

    /// <summary>What the line costs at its <see cref="UpperBound"/>: its share of the amount authorised.</summary>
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

    /// <summary>Internal: only <see cref="Order"/> creates a line; the quantity guard is on <c>AddLine</c>.</summary>
    internal static OrderLine For(ProductId productId, string unit, decimal quantity, Money unitPrice) =>
        new(OrderLineId.New(), productId, unit, quantity, unitPrice);

    internal void IncreaseQuantity(decimal by)
    {
        if (by <= 0)
            throw new DomainException("Quantity must be positive.");

        Quantity += by;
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
