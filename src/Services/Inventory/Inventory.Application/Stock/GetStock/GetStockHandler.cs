using System.Data;
using Common.Application;
using Dapper;

namespace Inventory.Application.Stock.GetStock;

/// <summary>§6.5's read side: Dapper over the write tables, available as of now (ADR-318).</summary>
public sealed class GetStockHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetStockQuery, Result<StockDto>>
{
    // Reserved is what every location has committed, enabled or not, since a disabled one's lines run their course.
    private static readonly string Sql =
        $"""
        SELECT
            i.ProductId,
            Available = {StockArithmetic.Available("i.ProductId")},
            Reserved = (
                SELECT COALESCE(SUM(c.Committed), 0)
                FROM inventory.LocationStocks c
                WHERE c.ProductId = i.ProductId
            ),
            i.UpdatedAt
        FROM inventory.StockItems i
        WHERE i.ProductId = @ProductId;
        """;

    public async Task<Result<StockDto>> HandleAsync(GetStockQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        StockDto? stock = await connection.QuerySingleOrDefaultAsync<StockDto>(
            new CommandDefinition(Sql, new { query.ProductId }, cancellationToken: ct));

        return stock is null ? Result.Failure<StockDto>(StockErrors.NotFound) : Result.Success(stock);
    }
}
