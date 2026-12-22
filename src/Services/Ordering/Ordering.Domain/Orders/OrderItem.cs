using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>A product as the customer orders it, priced and taxed by the caller from its own projection.</summary>
/// <param name="Tolerance">How far above the quantity the line may be packed, from zero to one (ADR-315).</param>
/// <param name="ProductName">The name the line keeps, or null where none has reached Ordering (ADR-333).</param>
/// <param name="Tax">Null for <see cref="TaxRate.None"/>.</param>
/// <param name="Location">Null leaves the choice to Inventory (ADR-358).</param>
public sealed record OrderItem(
    ProductId Product,
    string Unit,
    decimal Quantity,
    Money UnitPrice,
    decimal Tolerance,
    string? ProductName = null,
    TaxRate? Tax = null,
    LocationId? Location = null);
