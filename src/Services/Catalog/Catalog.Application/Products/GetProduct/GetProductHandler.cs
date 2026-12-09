using System.Data;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetProduct;

/// <summary>
/// §6.5's read side: the listing's select by id, a withdrawn product or a draft a 404 (ADR-074, ADR-292), with its
/// text per locale, attributes, price per measure, category and gallery (ADR-284, ADR-295, ADR-298, ADR-300).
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
            Unit              = p.Unit,
            NetContentAmount  = p.NetContentAmount,
            NetContentUnit    = p.NetContentUnit,
            Description       = p.Description,
            Brand             = p.Brand,
            Composition       = p.Composition,
            ShelfLifeDays     = p.ShelfLifeDays,
            CategoryId        = p.CategoryId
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

        SELECT i.Url
        FROM catalog.ProductGalleryImages i
        WHERE i.ProductId = @ProductId
        ORDER BY i.Position;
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
                    : row with
                    {
                        Localisations = (await results.ReadAsync<ProductLocalisationDto>()).AsList(),
                        Gallery = (await results.ReadAsync<string>()).AsList()
                    };
            },
            ct);

        return product is null
            ? Result.Failure<ProductPageDto>(ProductErrors.NotFound)
            : Result.Success(
                product with
                {
                    // After the cache, so the figure is always the served price's (ADR-295).
                    PricePerKilogramOrLitre = PricePerMeasureDto.Of(
                        product.Amount,
                        product.Currency,
                        product.Unit,
                        product.NetContentAmount,
                        product.NetContentUnit)
                });
    }
}
