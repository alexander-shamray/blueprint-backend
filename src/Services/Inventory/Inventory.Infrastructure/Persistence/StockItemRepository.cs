using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

internal sealed class StockItemRepository(InventoryDbContext db) : IStockItemRepository
{
    public Task<StockItem?> GetAsync(ProductId id, CancellationToken ct) =>
        db.StockItems.SingleOrDefaultAsync(s => s.Id == id, ct);

    // One JSON parameter whatever the count, so a set of any size is one cached plan and one round trip.
    public async Task<IReadOnlyDictionary<ProductId, StockItem>> ListAsync(
        IReadOnlyCollection<ProductId> ids,
        CancellationToken ct) =>
        await db.StockItems
            .Where(s => EF.Parameter(ids).Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, ct);
}
