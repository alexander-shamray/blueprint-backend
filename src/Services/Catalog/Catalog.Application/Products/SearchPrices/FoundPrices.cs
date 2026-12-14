using Catalog.Application.Products.GetPrices;

namespace Catalog.Application.Products.SearchPrices;

/// <summary>The prices found, newest product first, and the query answered where a typo was read (ADR-312).</summary>
public sealed record FoundPrices(IReadOnlyList<ProductPriceDto> Prices, string? CorrectedQuery);
