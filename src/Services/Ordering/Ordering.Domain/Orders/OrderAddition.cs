using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>A product an amendment puts on the order, priced now, in place of a line or beside them all (ADR-334).
/// </summary>
/// <param name="Location">One the order is filled from, or null where the order says which (ADR-358).</param>
public sealed record OrderAddition(
    ProductId Product,
    string Unit,
    decimal Quantity,
    Money UnitPrice,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    TaxRate? Tax = null,
    LocationId? Location = null);
