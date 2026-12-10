using Catalog.Application.Products.GetProducts;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// A product's names and the keys its listing is ordered and narrowed by, as a change to ADR-306's index carries them,
/// and whether the listing shows it (ADR-308).
/// </summary>
public sealed record ProductNames(ProductMatch Product, bool Listed, IReadOnlyList<string> Names);
