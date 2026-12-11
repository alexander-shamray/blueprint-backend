using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

internal sealed class StockItemRepository(InventoryDbContext db) : IStockItemRepository
{
    public Task<StockItem?> GetAsync(ProductId id, CancellationToken ct) =>
        db.StockItems.SingleOrDefaultAsync(s => s.Id == id, ct);
}
