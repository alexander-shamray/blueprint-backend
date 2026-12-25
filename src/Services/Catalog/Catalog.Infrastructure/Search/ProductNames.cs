using Catalog.Application.Products.GetProducts;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// A product's names and the keys its listing is ordered and narrowed by, as a change to ADR-306's index carries them,
/// and whether the search finds it (ADR-309, ADR-392).
/// </summary>
public sealed record ProductNames(ProductMatch Product, bool Searchable, IReadOnlyList<string> Names);
