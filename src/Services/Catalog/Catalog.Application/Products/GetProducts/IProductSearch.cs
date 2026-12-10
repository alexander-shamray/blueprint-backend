namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// The listing's search (ADR-306): the listed products whose names match what a caller typed, a typo, the other
/// keyboard layout and the other script allowed, from an index each replica holds in its own memory.
/// </summary>
public interface IProductSearch
{
    /// <summary>The products that match, as of a read begun after this call; empty where nothing does.</summary>
    /// <remarks>A match may name a product the listing no longer shows, so its predicates apply (ADR-306).</remarks>
    Task<IReadOnlyCollection<ProductMatch>> FindAsync(string search, CancellationToken ct);
}
