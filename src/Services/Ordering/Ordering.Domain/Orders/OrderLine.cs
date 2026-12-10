using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>A line on an order: an entity reached only through <see cref="Order"/>, its invariants' owner.</summary>
/// <remarks>Its own key type, never <see cref="OrderId"/>, so a line cannot equal its order (§5.5).</remarks>
public sealed class OrderLine : Entity<OrderLineId>
{
    public ProductId ProductId { get; private set; }

    /// <summary>The product's unit as the price projection held it, one <c>UnitsOfMeasure</c> lists (ADR-311).</summary>
    public string Unit { get; private set; } = null!;

    public decimal Quantity { get; private set; }
    public Money UnitPrice { get; private set; }

    public Money LineTotal => UnitPrice * Quantity;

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
}
