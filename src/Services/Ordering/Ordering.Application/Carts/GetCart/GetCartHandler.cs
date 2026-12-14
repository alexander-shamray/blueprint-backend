using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.GetCart;

public sealed class GetCartHandler(ICartReader carts, CartPricer pricer, ICurrentUser currentUser)
    : IQueryHandler<GetCartQuery, CartView>
{
    public async Task<CartView> HandleAsync(GetCartQuery query, CancellationToken ct)
    {
        // A subject that is no GUID has no cart, and a read never throws over one (§11.4).
        if (!currentUser.TryGetId(out Guid id))
            return CartView.None;

        CustomerId customer = new(id);

        return await pricer.ViewAsync(await carts.GetAsync(customer, ct), customer, ct);
    }
}
