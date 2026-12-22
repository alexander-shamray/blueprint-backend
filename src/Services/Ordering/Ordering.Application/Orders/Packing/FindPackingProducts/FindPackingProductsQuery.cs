using Common.Application;

namespace Ordering.Application.Orders.Packing.FindPackingProducts;

/// <summary>The products an order could be placed for now, whose names hold every word of <paramref name="Query"/>
/// or of which it is a barcode, by name; a blank one finds them all (ADR-333, ADR-360).</summary>
public sealed record FindPackingProductsQuery(string? Query, string? Cursor, int Limit)
    : IQuery<CursorPage<PackingProduct>>;

/// <summary>A product a packer can choose, with what a quantity of it is judged by (E.6.16).</summary>
/// <param name="Unit">A <c>UnitsOfMeasure</c> code.</param>
/// <param name="QuantityStep">The step it is ordered in (ADR-311).</param>
/// <param name="Prices">One for each currency it can be ordered in, never empty.</param>
public sealed record PackingProduct(
    Guid ProductId,
    string Name,
    string Unit,
    decimal QuantityStep,
    IReadOnlyList<PackingPrice> Prices);

/// <summary>The price of one unit.</summary>
public sealed record PackingPrice(decimal Amount, string Currency);
