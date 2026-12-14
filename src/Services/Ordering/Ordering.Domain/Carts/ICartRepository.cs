using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>A customer's one cart, to change; the view reads its own way (§6.5).</summary>
public interface ICartRepository
{
    Task<Cart?> GetAsync(CustomerId customer, CancellationToken ct);

    void Add(Cart cart);
}
