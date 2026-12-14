using System.Data;
using Catalog.Application.Products.GetPrices;
using Catalog.Application.Products.GetProducts;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.SearchPrices;

/// <summary>ADR-306's search in the listing's own order, priced by the read <c>GetPrices</c> makes (ADR-351).</summary>
/// <remarks>
/// It prices the newest <see cref="MaxLimit"/> matches and no more, so pricing a search costs one statement however
/// common its word; a match past those is not found (ADR-351).
/// </remarks>
public sealed class SearchPricesHandler(IDbConnectionFactory connections, IProductSearch products)
    : IQueryHandler<SearchPricesQuery, FoundPrices>
{
    /// <summary>The reply's ceiling, which a larger <c>limit</c> is clamped to, never refused (§6.5).</summary>
    public const int MaxLimit = GetPricesValidator.MaxProductIds;

    public async Task<FoundPrices> HandleAsync(SearchPricesQuery query, CancellationToken ct)
    {
        ProductSearchResult found = await products.FindAsync(query.Search.Trim(), ct);
        List<ProductMatch> newest =
            GetProductsHandler.Batch(found.Matches, ProductSort.Newest, after: null, MaxLimit);

        if (newest.Count == 0)
            return new FoundPrices([], null);

        using IDbConnection connection = connections.Create();

        // Upper-cased, as Money.Of stores it (GetPricesHandler).
        Dictionary<Guid, ProductPriceDto> priced = (await connection.QueryAsync<ProductPriceDto>(
            new CommandDefinition(
                GetPricesHandler.Sql,
                new { ProductIds = newest.Select(m => m.Id), Currency = query.Currency.ToUpperInvariant() },
                cancellationToken: ct))).ToDictionary(p => p.ProductId);

        return new FoundPrices(
            [
                .. newest
                    .Where(m => priced.ContainsKey(m.Id))
                    .Select(m => priced[m.Id])
                    .Take(Math.Clamp(query.Limit, 1, MaxLimit))
            ],
            found.CorrectedQuery);
    }
}
