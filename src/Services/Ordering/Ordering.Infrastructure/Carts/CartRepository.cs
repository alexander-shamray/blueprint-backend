using Microsoft.EntityFrameworkCore;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Carts;

internal sealed class CartRepository(OrderingDbContext db) : ICartRepository
{
    public Task<Cart?> GetAsync(CustomerId customer, CancellationToken ct) =>
        db.Carts.SingleOrDefaultAsync(c => c.CustomerId == customer, ct);

    public void Add(Cart cart) => db.Add(cart);
}
