using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>One product whose quantity a returned copy changed, judged against what was shared (ADR-355).</summary>
/// <param name="Shared">Null where the recipient added the product.</param>
/// <param name="Returned">Null where they took it out.</param>
public sealed record CartDifference(ProductId Product, decimal? Shared, decimal? Returned)
{
    /// <summary>In the order the lines were shared, and then what was added.</summary>
    public static IReadOnlyList<CartDifference> Between(
        IReadOnlyList<CartLine> shared,
        IReadOnlyList<CartLine> returned)
    {
        Dictionary<ProductId, decimal> before = shared.ToDictionary(l => l.Product, l => l.Quantity);
        Dictionary<ProductId, decimal> after = returned.ToDictionary(l => l.Product, l => l.Quantity);

        return
        [
            .. shared
                .Select(l => new CartDifference(
                    l.Product,
                    l.Quantity,
                    after.TryGetValue(l.Product, out decimal quantity) ? quantity : null))
                .Where(d => d.Shared != d.Returned),
            .. returned
                .Where(l => !before.ContainsKey(l.Product))
                .Select(l => new CartDifference(l.Product, null, l.Quantity))
        ];
    }
}
