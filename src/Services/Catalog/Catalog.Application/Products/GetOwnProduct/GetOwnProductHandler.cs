using System.Data;
using Catalog.Application.Products.GetProduct;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetOwnProduct;

/// <summary>
/// §6.5's read side over the write tables, narrowed to the caller's own row, a withdrawn one included; another
/// seller's product is the 404 an unknown id is (ADR-074).
/// </summary>
public sealed class GetOwnProductHandler(IDbConnectionFactory connections, ICurrentUser currentUser)
    : IQueryHandler<GetOwnProductQuery, Result<OwnProductDetailDto>>
{
    private const string Sql =
        """
        SELECT
            ProductId                     = p.Id,
            Name                          = p.Name,
            ThumbnailUrl                  = p.ThumbnailUrl,
            Amount                        = p.PriceAmount,
            Currency                      = p.PriceCurrency,
            Unit                          = p.Unit,
            QuantityStep                  = p.QuantityStep,
            QuantityTolerance             = p.QuantityTolerance,
            TaxCategory                   = p.TaxCategory,
            PublishedAt                   = p.PublishedAt,
            WithdrawnAt                   = p.WithdrawnAt,
            Status                        = p.Status,
            SuspendedBySource             = p.SuspendedBySource,
            SuspendedByOperator           = p.SuspendedByOperator,
            ExternalId                    = p.ExternalId,
            AccountingName                = p.AccountingName,
            MinimumRemainingShelfLifeDays = p.MinimumRemainingShelfLifeDays,
            Description                   = p.Description,
            Brand                         = p.Brand,
            Composition                   = p.Composition,
            NetContentAmount              = p.NetContentAmount,
            NetContentUnit                = p.NetContentUnit,
            ShelfLifeDays                 = p.ShelfLifeDays,
            CategoryId                    = p.CategoryId
        FROM catalog.Products p
        WHERE p.Id = @ProductId
            AND p.SellerId = @SellerId;

        SELECT b.Barcode
        FROM catalog.ProductBarcodes b
        WHERE b.ProductId = @ProductId
        ORDER BY b.Barcode;

        SELECT l.Locale, l.Name, l.Description
        FROM catalog.ProductLocalisations l
        WHERE l.ProductId = @ProductId
        ORDER BY l.Locale;

        SELECT i.[Key], i.Url
        FROM catalog.ProductGalleryImages i
        WHERE i.ProductId = @ProductId
        ORDER BY i.Position;
        """;

    public async Task<Result<OwnProductDetailDto>> HandleAsync(GetOwnProductQuery query, CancellationToken ct)
    {
        // A subject that is not a GUID sells nothing (§11.4).
        if (!currentUser.TryGetId(out Guid seller))
            return Result.Failure<OwnProductDetailDto>(ProductErrors.NotFound);

        using IDbConnection connection = connections.Create();
        using SqlMapper.GridReader results = await connection.QueryMultipleAsync(
            new CommandDefinition(Sql, new { query.ProductId, SellerId = seller }, cancellationToken: ct));

        OwnProductDetailDto? product = await results.ReadSingleOrDefaultAsync<OwnProductDetailDto>();
        if (product is null)
            return Result.Failure<OwnProductDetailDto>(ProductErrors.NotFound);

        return Result.Success(
            product with
            {
                Barcodes = (await results.ReadAsync<string>()).AsList(),
                Localisations = (await results.ReadAsync<ProductLocalisationDto>()).AsList(),
                Gallery = (await results.ReadAsync<GalleryImageDto>()).AsList()
            });
    }
}
