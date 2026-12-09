using System.Data;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetProduct;

/// <summary>
/// §6.5's read side: the listing's select by id, a withdrawn product or a draft the 404 an unknown one is (ADR-074,
/// ADR-292), with its text in every locale (ADR-284), its attributes and price per kilogram or litre (ADR-295).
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
            Description       = p.Description,
            Unit              = p.Unit,
            Brand             = p.Brand,
            Composition       = p.Composition,
            NetContentAmount  = p.NetContentAmount,
            NetContentUnit    = p.NetContentUnit,
            ShelfLifeDays     = p.ShelfLifeDays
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
            : Result.Success(product with { PricePerKilogramOrLitre = PricePerMeasureOf(product) });
    }

    // After the cache, so the figure is always the served price's (ADR-295).
    private static PricePerMeasureDto? PricePerMeasureOf(ProductPageDto row)
    {
        NetContent? content = row.NetContentAmount is { } amount ? NetContent.Of(amount, row.NetContentUnit!) : null;

        Money price = Money.Of(row.Amount, row.Currency);

        return NetContent.PricePerKilogramOrLitre(price, row.Unit, content) is { } perMeasure
            ? new PricePerMeasureDto(perMeasure.Price.Amount, perMeasure.Price.Currency, perMeasure.Per)
            : null;
    }
}
