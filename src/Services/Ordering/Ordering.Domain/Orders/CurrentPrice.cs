namespace Ordering.Domain.Orders;

/// <summary>What a product costs now, in the order's currency.</summary>
/// <param name="Unit">A <c>UnitsOfMeasure</c> code: a price by another unit than the line's is not its price.</param>
public sealed record CurrentPrice(decimal UnitPrice, string Unit);
