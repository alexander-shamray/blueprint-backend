using System.Data;
using Common.Application;
using Dapper;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Projections;

/// <summary>What was counted of an order, a row each, so a redelivery counts nothing (§13.3).</summary>
internal static class CountedFacts
{
    private const string ClaimSql =
        """
        INSERT INTO ordering.OrderCountedFacts (OrderId, Fact)
        SELECT @OrderId, @Fact
        WHERE NOT EXISTS (
            SELECT 1
            FROM ordering.OrderCountedFacts WITH (UPDLOCK, HOLDLOCK)
            WHERE OrderId = @OrderId
                AND Fact = @Fact);
        """;

    /// <summary>True for the one caller whose claim inserted the row, which is the one that counts.</summary>
    public static async Task<bool> ClaimAsync(
        IDbConnectionFactory connections,
        OrderId order,
        string fact,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return await connection.ExecuteAsync(
            new CommandDefinition(ClaimSql, new { OrderId = order.Value, Fact = fact }, cancellationToken: ct)) > 0;
    }
}
