using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>The prices <c>OrderPricer</c> builds an order's lines from (§6.4).</summary>
/// <remarks>
/// A port over a local projection, never a gRPC call inside the write transaction (§6.3, ADR-002). A product never
/// priced in the asked-for currency has no row, and the order is refused (§6.6).
/// </remarks>
public interface IProductPriceReader
{
    Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
        IReadOnlyCollection<ProductId> productIds,
        string currency,
        CancellationToken ct);
}

/// <summary>A product's price, the unit and step a quantity of it is judged in, and how far above it a line may be
/// packed (ADR-268, ADR-311, ADR-315).</summary>
/// <param name="Name">Null where no event that names it has arrived (ADR-333).</param>
/// <param name="TaxCategory">As Catalog published it, whether or not the table has it; null for none.</param>
public sealed record PricedProduct(
    Money UnitPrice,
    string Unit,
    decimal QuantityStep,
    decimal QuantityTolerance,
    string? Name = null,
    string? TaxCategory = null);
