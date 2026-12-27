namespace Catalog.Domain.Products;

/// <summary>Collection-like access to the aggregate root, one per aggregate (§5.6).</summary>
/// <remarks>Writes load through here; reads go through Dapper, never here (§6.5).</remarks>
public interface IProductRepository
{
    Task<Product?> GetAsync(ProductId id, CancellationToken ct);

    void Add(Product product);

    /// <summary>Holds the product's row until the caller's transaction ends, so a second writer waits.</summary>
    /// <remarks>For a write that may change only the product's children, which no row version sees (ADR-300).</remarks>
    Task LockAsync(ProductId id, CancellationToken ct);

    /// <summary>The seller's product with the identifier, withdrawn ones included, held as the call above holds it;
    /// or null, no other caller giving one the identifier until this transaction ends (ADR-362).</summary>
    Task<Product?> HoldByExternalIdAsync(SellerId seller, string externalId, CancellationToken ct);

    /// <summary>Whether one of the seller's products has the identifier, withdrawn ones included.</summary>
    /// <remarks>An answer of no holds until the caller's transaction ends, as the next one's does (ADR-283).</remarks>
    Task<bool> IsExternalIdTakenAsync(SellerId seller, string externalId, CancellationToken ct);

    /// <summary>One of the barcodes that is taken for another of the seller's products, or null.</summary>
    Task<string?> FindTakenBarcodeAsync(
        SellerId seller,
        ProductId product,
        IReadOnlyCollection<string> barcodes,
        CancellationToken ct);

    /// <summary>How many of the seller's products are published and not withdrawn.</summary>
    /// <remarks>It holds no lock, so publications in flight together may pass the bound (ADR-392).</remarks>
    Task<int> CountListedAsync(SellerId seller, CancellationToken ct);

    /// <summary>How many of the seller's products are drafts and not withdrawn, with no lock either (ADR-405).</summary>
    Task<int> CountDraftsAsync(SellerId seller, CancellationToken ct);
}
