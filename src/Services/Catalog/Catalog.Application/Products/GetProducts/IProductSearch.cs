namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// The listing's search (ADR-306): the listed products whose names match what a caller typed, a typo, the other
/// keyboard layout and the other script allowed, from an index each replica holds in its own memory.
/// </summary>
public interface IProductSearch
{
    /// <summary>
    /// The products that match, as of a read begun after this call, empty where nothing does, and the query answered
    /// where it corrected the search (ADR-312).
    /// </summary>
    /// <remarks>A match may name a product the listing no longer shows, so its predicates apply (ADR-306).</remarks>
    Task<ProductSearchResult> FindAsync(string search, CancellationToken ct);

    /// <summary>
    /// The names of the products that match, each where every word of a reading begins one of its own words, the
    /// closest first and at most <paramref name="limit"/> of them, each once whatever its case (ADR-312).
    /// </summary>
    Task<IReadOnlyList<string>> SuggestAsync(string prefix, int limit, CancellationToken ct);
}
