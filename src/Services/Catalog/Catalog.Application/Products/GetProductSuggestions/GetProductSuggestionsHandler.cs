using Catalog.Application.Products.GetProducts;
using Common.Application;

namespace Catalog.Application.Products.GetProductSuggestions;

/// <summary>
/// ADR-312's suggestions, answered from ADR-306's index alone, beyond the read of what changed every search makes: a
/// ranked list cut at <see cref="MaxLimit"/>, with no cursor (§6.5).
/// </summary>
public sealed class GetProductSuggestionsHandler(IProductSearch products)
    : IQueryHandler<GetProductSuggestionsQuery, ProductSuggestionsDto>
{
    /// <summary>The suggestions' ceiling: a larger <c>limit</c> is clamped to it, never refused (§6.5).</summary>
    public const int MaxLimit = 10;

    public async Task<ProductSuggestionsDto> HandleAsync(GetProductSuggestionsQuery query, CancellationToken ct) =>
        new(query.Prefix is { } prefix
            ? await products.SuggestAsync(prefix, Math.Clamp(query.Limit ?? MaxLimit, 1, MaxLimit), ct)
            : []);
}
