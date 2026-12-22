namespace Inventory.Domain.Stock;

public interface IStockItemRepository
{
    /// <summary>The product's stock as the ledger's last statement in this transaction left it.</summary>
    Task<StockItem?> GetAsync(ProductId id, CancellationToken ct);

    /// <summary><see cref="GetAsync"/> for a set, in one read; a product with no row is absent.</summary>
    Task<IReadOnlyDictionary<ProductId, StockItem>> ListAsync(
        IReadOnlyCollection<ProductId> ids,
        CancellationToken ct);
}
