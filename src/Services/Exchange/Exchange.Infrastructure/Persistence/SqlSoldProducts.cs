using System.Data;
using System.Text.Json;
using Common.Application;
using Dapper;
using Exchange.Application.Sales;

namespace Exchange.Infrastructure.Persistence;

/// <summary>The import's map of products, read from the platform's side (ADR-368).</summary>
internal sealed class SqlSoldProducts(IDbConnectionFactory connections) : ISoldProducts
{
    private const string Sql =
        """
        SELECT p.ProductId, p.ExternalId
        FROM exchange.KnownProducts p
            INNER JOIN OPENJSON(@Products) WITH (ProductId uniqueidentifier '$') i
                ON i.ProductId = p.ProductId
        ORDER BY p.ExternalId;
        """;

    private sealed record Named(Guid ProductId, string ExternalId);

    public async Task<IReadOnlyDictionary<Guid, string>> ExternalIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        IEnumerable<Named> named = await connection.QueryAsync<Named>(
            new CommandDefinition(
                Sql,
                new { Products = JsonSerializer.Serialize(productIds) },
                cancellationToken: ct));

        return named.DistinctBy(p => p.ProductId).ToDictionary(p => p.ProductId, p => p.ExternalId);
    }
}
