using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>What a merge had no room for, so that the customer is told rather than left to notice (ADR-350).</summary>
public sealed record CartLeftOut(IReadOnlyList<ProductId> Products, IReadOnlyList<string> Codes)
{
    public static CartLeftOut Nothing { get; } = new([], []);
}
