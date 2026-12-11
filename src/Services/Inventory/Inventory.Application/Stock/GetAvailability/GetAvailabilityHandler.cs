using System.Data;
using Common.Application;
using Dapper;

namespace Inventory.Application.Stock.GetAvailability;

/// <summary>§6.5's read side, Dapper over the write tables, answering ADR-154's hop with a flag and no count.</summary>
public sealed class GetAvailabilityHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetAvailabilityQuery, IReadOnlyList<ProductAvailabilityDto>>
{
    // Worked out as of now rather than read from the row, so a batch past its sellable-until instant is out (ADR-318).
    private static readonly string Sql =
        $"""
        SELECT
            i.ProductId,
            InStock = CAST(CASE WHEN {StockArithmetic.Available("i.ProductId")} > 0 THEN 1 ELSE 0 END AS bit)
        FROM inventory.StockItems i
        WHERE i.ProductId IN @ProductIds;
        """;

    public async Task<IReadOnlyList<ProductAvailabilityDto>> HandleAsync(
        GetAvailabilityQuery query,
        CancellationToken ct)
    {
        // No ids is a legal request, answered without a round trip; the ceiling is GetAvailabilityValidator's.
        if (query.ProductIds.Count == 0)
            return [];

        using IDbConnection connection = connections.Create();

        IEnumerable<ProductAvailabilityDto> rows = await connection.QueryAsync<ProductAvailabilityDto>(
            new CommandDefinition(Sql, new { ProductIds = query.ProductIds.Distinct() }, cancellationToken: ct));

        return [.. rows];
    }
}
