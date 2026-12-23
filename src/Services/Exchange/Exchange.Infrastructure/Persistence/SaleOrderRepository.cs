using Exchange.Domain.Sales;
using Microsoft.EntityFrameworkCore;

namespace Exchange.Infrastructure.Persistence;

internal sealed class SaleOrderRepository(ExchangeDbContext db) : ISaleOrderRepository
{
    public async Task<SaleOrder> GetOrAddForUpdateAsync(OrderId id, CancellationToken ct)
    {
        if (await FindForUpdateAsync(id, ct) is { } known)
            return known;

        SaleOrder first = new(id);
        db.Add(first);
        return first;
    }

    public async Task<SaleOrder?> FindByDocumentForUpdateAsync(DocumentId id, CancellationToken ct)
    {
        // A document's order never changes, so it is read before the lock.
        OrderId? order = await db.SaleOrders
            .AsNoTracking()
            .Where(o => o.Documents.Any(d => d.Id == id))
            .Select(o => (OrderId?)o.Id)
            .SingleOrDefaultAsync(ct);

        return order is { } of ? await FindForUpdateAsync(of, ct) : null;
    }

    private async Task<SaleOrder?> FindForUpdateAsync(OrderId id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "An order's sale is held only inside the unit of work's transaction (§6.3).");
        }

        // The lock probe runs first and on its own: UPDLOCK on the row, or a key-range lock on its absence, held
        // until the transaction ends. EF's query below then reads what the probe locked.
        await db.Database.ExecuteSqlAsync(
            $"SELECT OrderId FROM exchange.SaleOrders WITH (UPDLOCK, HOLDLOCK) WHERE OrderId = {id.Value};",
            ct);

        return await db.SaleOrders.Include(o => o.Documents).SingleOrDefaultAsync(o => o.Id == id, ct);
    }
}
