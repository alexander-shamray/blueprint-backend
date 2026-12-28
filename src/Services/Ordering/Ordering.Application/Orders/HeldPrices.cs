using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>An unpaid order beside the prices of now.</summary>
/// <remarks>Never the external pricing service's: it prices charges and discounts, which stay as placed (ADR-420).
/// </remarks>
internal static class HeldPrices
{
    public static async Task<PriceComparison> CompareAsync(
        Order order,
        IProductPriceReader prices,
        TaxOptions tax,
        CancellationToken ct)
    {
        IReadOnlyDictionary<ProductId, PricedProduct> current = await prices.GetAsync(
            [.. order.Lines.Select(l => l.ProductId).Distinct()],
            order.Total.Currency,
            ct);

        return order.Compare(
            current.ToDictionary(p => p.Key, p => new CurrentPrice(p.Value.UnitPrice.Amount, p.Value.Unit)),
            tax.PricesIncludeTax);
    }
}
