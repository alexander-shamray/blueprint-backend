namespace Exchange.Domain.Sales;

/// <summary>Each read holds the order until the unit of work ends.</summary>
public interface ISaleOrderRepository
{
    Task<SaleOrder> GetOrAddForUpdateAsync(OrderId id, CancellationToken ct);

    /// <summary>The order a document is of, or null where there is no such document.</summary>
    Task<SaleOrder?> FindByDocumentForUpdateAsync(DocumentId id, CancellationToken ct);
}
