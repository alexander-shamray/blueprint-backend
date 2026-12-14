using Microsoft.EntityFrameworkCore;
using Ordering.Domain.Carts;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Carts;

internal sealed class VisitorCartRepository(OrderingDbContext db) : IVisitorCartRepository
{
    private const string LockedSql = "SELECT * FROM ordering.VisitorCarts WITH (UPDLOCK) WHERE TokenHash = {0}";

    // The row is the lock, where a customer's cart has ADR-137's: no erasure and no order comes to this one.
    public Task<VisitorCart?> GetAsync(VisitorCartKey key, CancellationToken ct) =>
        db.VisitorCarts.FromSqlRaw(LockedSql, Convert.FromHexString(key.Hash)).SingleOrDefaultAsync(ct);

    public void Add(VisitorCart cart) => db.Add(cart);

    public void Remove(VisitorCart cart) => db.Remove(cart);
}
