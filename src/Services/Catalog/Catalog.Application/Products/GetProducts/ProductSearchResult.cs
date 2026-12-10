namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// What a search matched, and the query it answered in its place where it read what was typed as a typo or in the
/// other keyboard layout; null where it answered the search as typed or matched nothing (ADR-312).
/// </summary>
public sealed record ProductSearchResult(IReadOnlyCollection<ProductMatch> Matches, string? CorrectedQuery);
