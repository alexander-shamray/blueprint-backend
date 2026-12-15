using Microsoft.EntityFrameworkCore;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Infrastructure.Persistence;

internal sealed class OrderRecordRepository(ReceiptsDbContext db) : IOrderRecordRepository
{
    public async Task<OrderRecord> GetOrAddForUpdateAsync(OrderId id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "An order's record is read only inside the unit of work's transaction (§6.3).");
        }

        // The lock probe runs first and on its own: UPDLOCK on the row, or a key-range lock on its absence, held
        // until the transaction ends. EF's query below then reads what the probe locked.
        await db.Database.ExecuteSqlAsync(
            $"SELECT OrderId FROM receipts.Orders WITH (UPDLOCK, HOLDLOCK) WHERE OrderId = {id.Value};",
            ct);

        OrderRecord? known = await db.Orders.SingleOrDefaultAsync(o => o.Id == id, ct);
        if (known is not null)
            return known;

        OrderRecord first = new(id);
        db.Add(first);
        return first;
    }

    public void AddReceipts(IReadOnlyList<Receipt> due) => db.AddRange(due);
}
