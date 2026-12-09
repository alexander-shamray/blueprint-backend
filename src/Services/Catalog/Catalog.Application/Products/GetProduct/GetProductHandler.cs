using System.Data;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetProduct;

/// <summary>
/// §6.5's read side over the write tables: the listing's select, narrowed to one id, so a withdrawn product or a draft
/// is the same 404 as an unknown one (ADR-074, ADR-292), and the product's text in every locale (ADR-284).
/// </summary>
/// <remarks>Cached, unlike the listing: <see cref="IProductReadCache"/> names this row's invalidators.</remarks>
public sealed class GetProductHandler(IDbConnectionFactory connections, IProductReadCache cache)
    : IQueryHandler<GetProductQuery, Result<ProductPageDto>>
{
    // The level is cast, so the row's constructor still matches once its column is a decimal (ADR-282).
    private const string Sql =
        """
        SELECT
            ProductId         = p.Id,
            Name              = p.Name,
            ThumbnailUrl      = p.ThumbnailUrl,
            Amount            = p.PriceAmount,
            Currency          = p.PriceCurrency,
            PublishedAt       = p.PublishedAt,
            QuantityAvailable = CAST(s.QuantityAvailable AS int),
            Description       = p.Description
        FROM catalog.Products p
        LEFT JOIN catalog.StockLevels s
            ON s.ProductId = p.Id
        WHERE p.Id = @ProductId
            AND p.WithdrawnAt IS NULL
            AND p.Status = 'Published';

        SELECT l.Locale, l.Name, l.Description
        FROM catalog.ProductLocalisations l
        WHERE l.ProductId = @ProductId
        ORDER BY l.Locale;
        """;

    public async Task<Result<ProductPageDto>> HandleAsync(GetProductQuery query, CancellationToken ct)
    {
        ProductPageDto? product = await cache.GetOrLoadAsync(
            query.ProductId,
            async token =>
            {
                using IDbConnection connection = connections.Create();
                using SqlMapper.GridReader results = await connection.QueryMultipleAsync(
                    new CommandDefinition(Sql, new { query.ProductId }, cancellationToken: token));

                ProductPageDto? row = await results.ReadSingleOrDefaultAsync<ProductPageDto>();
                return row is null
                    ? null
                    : row with { Localisations = (await results.ReadAsync<ProductLocalisationDto>()).AsList() };
            },
            ct);

        return product is null
            ? Result.Failure<ProductPageDto>(ProductErrors.NotFound)
            : Result.Success(product);
    }
}
