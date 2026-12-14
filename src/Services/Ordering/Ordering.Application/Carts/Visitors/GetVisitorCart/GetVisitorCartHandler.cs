using Common.Application;
using Ordering.Application.Carts.GetCart;

namespace Ordering.Application.Carts.Visitors.GetVisitorCart;

public sealed class GetVisitorCartHandler(ICartReader carts, CartPricer pricer)
    : IQueryHandler<GetVisitorCartQuery, CartView>
{
    // No customer even where the caller is one: the cart is not theirs until it is merged.
    public async Task<CartView> HandleAsync(GetVisitorCartQuery query, CancellationToken ct) =>
        await pricer.ViewAsync(query.Cart is { } key ? await carts.GetAsync(key, ct) : null, null, ct);
}
