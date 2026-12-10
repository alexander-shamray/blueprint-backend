using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>The prices <c>PlaceOrderHandler</c> builds its lines from (§6.4).</summary>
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

/// <summary>A product's price, and the unit and step a quantity of it is judged in (ADR-268, ADR-311).</summary>
public sealed record PricedProduct(Money UnitPrice, string Unit, decimal QuantityStep);
