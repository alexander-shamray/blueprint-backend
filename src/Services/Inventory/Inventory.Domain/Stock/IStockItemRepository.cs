namespace Inventory.Domain.Stock;

public interface IStockItemRepository
{
    /// <summary>The product's stock as the ledger's last statement in this transaction left it.</summary>
    Task<StockItem?> GetAsync(ProductId id, CancellationToken ct);
}
