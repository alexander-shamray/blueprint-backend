using Microsoft.EntityFrameworkCore;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Carts;

internal sealed class ReturnedCartRepository(OrderingDbContext db) : IReturnedCartRepository
{
    public Task<ReturnedCart?> GetAsync(Guid id, CustomerId sender, CancellationToken ct) =>
        db.ReturnedCarts.SingleOrDefaultAsync(c => c.Id == id && c.Sender == sender, ct);

    public Task<ReturnedCart?> GetAsync(SharedCartKey shared, CustomerId recipient, CancellationToken ct) =>
        db.ReturnedCarts.SingleOrDefaultAsync(c => c.Shared == shared && c.Recipient == recipient, ct);

    public void Add(ReturnedCart cart) => db.Add(cart);
}
