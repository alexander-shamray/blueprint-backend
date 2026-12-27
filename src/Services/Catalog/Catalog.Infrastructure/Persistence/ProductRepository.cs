using Catalog.Domain.Products;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Infrastructure.Persistence;

/// <summary>§5.6's implementation half, matching the port.</summary>
internal sealed class ProductRepository(CatalogDbContext db) : IProductRepository
{
    /// <summary>Whole, since replacing barcodes and withdrawing act on the whole set (§5.6).</summary>
    /// <remarks>Split, so the collections are read side by side rather than as their product (§7.2).</remarks>
    public Task<Product?> GetAsync(ProductId id, CancellationToken ct) =>
        db.Set<Product>()
            .Include(p => p.Barcodes)
            .Include(p => p.Localisations)
            .Include(p => p.Gallery)
            .AsSplitQuery()
            .SingleOrDefaultAsync(p => p.Id == id, ct);

    public void Add(Product product) => db.Add(product);

    // A read rather than a hint on the load, since EF's include queries would each need one.
    public Task LockAsync(ProductId id, CancellationToken ct) =>
        db.Database
            .SqlQuery<Guid>(
                $"SELECT Value = p.Id FROM catalog.Products p WITH (UPDLOCK, HOLDLOCK) WHERE p.Id = {id.Value}")
            .ToListAsync(ct);

    // One batch for the identifier's range and the row, since an import takes both once a record.
    public async Task<Product?> HoldByExternalIdAsync(SellerId seller, string externalId, CancellationToken ct)
    {
        List<Guid> held = await db.Database
            .SqlQuery<Guid>(
                $"""
                DECLARE @Id uniqueidentifier;

                SELECT @Id = p.Id
                FROM catalog.Products p WITH (UPDLOCK, HOLDLOCK)
                WHERE p.SellerId = {seller.Value}
                    AND p.ExternalId = {externalId};

                SELECT Value = p.Id
                FROM catalog.Products p WITH (UPDLOCK, HOLDLOCK)
                WHERE p.Id = @Id;
                """)
            .ToListAsync(ct);

        // At most one, by the unique index.
        return held is [var id] ? await GetAsync(new ProductId(id), ct) : null;
    }

    // UPDLOCK and HOLDLOCK keep the key's range until the commit, so a second writer of the same identifier waits and
    // is refused by the rule, where the unique index alone would fail it with a 500. The next read is the same.
    public async Task<bool> IsExternalIdTakenAsync(SellerId seller, string externalId, CancellationToken ct)
    {
        List<Guid> holders = await db.Database
            .SqlQuery<Guid>(
                $"""
                SELECT Value = p.Id
                FROM catalog.Products p WITH (UPDLOCK, HOLDLOCK)
                WHERE p.SellerId = {seller.Value}
                    AND p.ExternalId = {externalId}
                """)
            .ToListAsync(ct);

        return holders.Count > 0;
    }

    public async Task<string?> FindTakenBarcodeAsync(
        SellerId seller,
        ProductId product,
        IReadOnlyCollection<string> barcodes,
        CancellationToken ct)
    {
        // One range at a time in one order, so two writers of overlapping sets wait rather than deadlock.
        foreach (string barcode in barcodes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            List<Guid> holders = await db.Database
                .SqlQuery<Guid>(
                    $"""
                    SELECT Value = b.ProductId
                    FROM catalog.ProductBarcodes b WITH (UPDLOCK, HOLDLOCK)
                    WHERE b.SellerId = {seller.Value}
                        AND b.Barcode = {barcode}
                    """)
                .ToListAsync(ct);

            if (holders.Any(holder => holder != product.Value))
                return barcode;
        }

        return null;
    }

    public Task<int> CountListedAsync(SellerId seller, CancellationToken ct) =>
        db.Set<Product>()
            .CountAsync(p => p.Seller == seller && p.Status == ProductStatus.Published && p.WithdrawnAt == null, ct);

    public Task<int> CountDraftsAsync(SellerId seller, CancellationToken ct) =>
        db.Set<Product>()
            .CountAsync(p => p.Seller == seller && p.Status == ProductStatus.Draft && p.WithdrawnAt == null, ct);
}
