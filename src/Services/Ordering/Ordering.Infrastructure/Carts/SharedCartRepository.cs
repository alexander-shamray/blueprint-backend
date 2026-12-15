using Microsoft.EntityFrameworkCore;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Carts;

internal sealed class SharedCartRepository(OrderingDbContext db) : ISharedCartRepository
{
    private const string LockedSql = "SELECT * FROM ordering.SharedCarts WITH (UPDLOCK) WHERE SharedCartToken = {0}";

    public Task<SharedCart?> GetAsync(SharedCartKey key, CancellationToken ct) =>
        db.SharedCarts.FromSqlRaw(LockedSql, SharedCartMapping.ToBytes(key)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<SharedCart>> OfAsync(CustomerId sender, CancellationToken ct) =>
        await db.SharedCarts.Where(c => c.Sender == sender).ToListAsync(ct);

    public void Add(SharedCart cart) => db.Add(cart);

    public void Remove(SharedCart cart) => db.Remove(cart);
}
