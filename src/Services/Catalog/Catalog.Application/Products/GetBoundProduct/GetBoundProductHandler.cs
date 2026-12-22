using System.Data;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.GetBoundProduct;

/// <summary>§6.5's read side: a draft and a withdrawn product too, since an identifier names one for good.</summary>
public sealed class GetBoundProductHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetBoundProductQuery, Result<BoundProductDto>>
{
    private const string Sql =
        """
        SELECT
            ProductId                     = p.Id,
            MinimumRemainingShelfLifeDays = p.MinimumRemainingShelfLifeDays
        FROM catalog.Products p
        WHERE p.SellerId = @SellerId
            AND p.ExternalId = @ExternalId;
        """;

    public async Task<Result<BoundProductDto>> HandleAsync(GetBoundProductQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        BoundProductDto? product = await connection.QuerySingleOrDefaultAsync<BoundProductDto>(
            new CommandDefinition(Sql, new { query.SellerId, query.ExternalId }, cancellationToken: ct));

        return product is null
            ? Result.Failure<BoundProductDto>(ProductErrors.NotFound)
            : Result.Success(product);
    }
}
