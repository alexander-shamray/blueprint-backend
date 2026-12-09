using System.Data;
using Common.Application;
using Dapper;

namespace Inventory.Application.Stock.GetStock;

/// <summary>§6.5's read side: Dapper over the write table.</summary>
public sealed class GetStockHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetStockQuery, Result<StockDto>>
{
    // Cast, so StockDto's constructor still matches once the columns are decimals (ADR-281).
    private const string Sql =
        """
        SELECT
            ProductId,
            Available = CAST(Available AS int),
            Reserved  = CAST(Reserved AS int),
            UpdatedAt
        FROM inventory.StockItems
        WHERE ProductId = @ProductId;
        """;

    public async Task<Result<StockDto>> HandleAsync(GetStockQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        StockDto? stock = await connection.QuerySingleOrDefaultAsync<StockDto>(
            new CommandDefinition(Sql, new { query.ProductId }, cancellationToken: ct));

        return stock is null ? Result.Failure<StockDto>(StockErrors.NotFound) : Result.Success(stock);
    }
}
