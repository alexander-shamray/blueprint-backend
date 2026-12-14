using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>A product an amendment puts on the order, priced now, in place of a line or beside them all (ADR-334).
/// </summary>
public sealed record OrderAddition(
    ProductId Product,
    string Unit,
    decimal Quantity,
    Money UnitPrice,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    TaxRate? Tax = null);
