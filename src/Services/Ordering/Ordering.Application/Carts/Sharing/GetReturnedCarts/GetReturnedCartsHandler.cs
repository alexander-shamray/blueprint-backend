using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.Sharing.GetReturnedCarts;

public sealed class GetReturnedCartsHandler(ISharedCartReader returned, ICartReader carts, ICurrentUser currentUser)
    : IQueryHandler<GetReturnedCartsQuery, IReadOnlyList<ReturnedCartView>>
{
    /// <summary>The latest of them; one settled makes room for the next.</summary>
    public const int MaxReturned = 20;

    public async Task<IReadOnlyList<ReturnedCartView>> HandleAsync(GetReturnedCartsQuery query, CancellationToken ct)
    {
        // A subject that is no GUID shared nothing, and a read never throws over one (§11.4).
        if (!currentUser.TryGetId(out Guid id))
            return [];

        CustomerId customer = new(id);
        IReadOnlyList<ReturnedCartContents> waiting = await returned.ReturnedToAsync(customer, MaxReturned, ct);
        if (waiting.Count == 0)
            return [];

        CartContents? cart = await carts.GetAsync(customer, ct);
        Dictionary<ProductId, decimal> held = (cart?.Lines ?? []).ToDictionary(l => l.Product, l => l.Quantity);

        return
        [
            .. waiting.Select(w => new ReturnedCartView(
                w.Id,
                w.ReturnedAt,
                [
                    .. w.Differences.Select(d => new ReturnedDifferenceView(
                        d.Difference.Product.Value,
                        d.ProductName,
                        d.Unit,
                        d.Difference.Shared,
                        d.Difference.Returned,
                        held.TryGetValue(d.Difference.Product, out decimal quantity) ? quantity : null))
                ]))
        ];
    }
}
