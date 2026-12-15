using System.Data;
using System.Text.Json;
using Common.Application;
using Common.Domain;
using Dapper;
using Ordering.Application.Carts.Sharing;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

internal sealed class SqlSharedCartReader(IDbConnectionFactory connections) : ISharedCartReader
{
    private const string SharedSql =
        """
        SELECT
            Sender,
            Currency,
            Lines,
            ExpiresAt
        FROM ordering.SharedCarts
        WHERE SharedCartToken = @Token;
        """;

    private const string ReturnedSql =
        """
        SELECT TOP (@AtMost)
            Id,
            ReturnedAt,
            Differences
        FROM ordering.ReturnedCarts
        WHERE Sender = @Sender
            AND Differences <> N'[]'
        ORDER BY ReturnedAt DESC, Id;
        """;

    private const string ProductsSql =
        """
        SELECT
            ProductId = CONVERT(uniqueidentifier, p.value),
            n.Name,
            Unit = COALESCE(u.Unit, @Piece)
        FROM OPENJSON(@Products) AS p
            LEFT JOIN ordering.Products AS n
                ON n.ProductId = CONVERT(uniqueidentifier, p.value)
            LEFT JOIN ordering.ProductUnits AS u
                ON u.ProductId = CONVERT(uniqueidentifier, p.value);
        """;

    public async Task<SharedCartContents?> GetAsync(SharedCartKey key, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        SharedRow? row = await connection.QuerySingleOrDefaultAsync<SharedRow>(
            new CommandDefinition(SharedSql, new { Token = SharedCartMapping.ToBytes(key) }, cancellationToken: ct));

        return row is null
            ? null
            : new SharedCartContents(
                new CustomerId(row.Sender),
                row.Currency,
                CartJson.ReadLines(row.Lines),
                row.ExpiresAt);
    }

    public async Task<IReadOnlyList<ReturnedCartContents>> ReturnedToAsync(
        CustomerId sender,
        int atMost,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        (ReturnedRow Row, IReadOnlyList<CartDifference> Differences)[] returned =
        [
            .. (await connection.QueryAsync<ReturnedRow>(
                    new CommandDefinition(
                        ReturnedSql,
                        new { Sender = sender.Value, AtMost = atMost },
                        cancellationToken: ct)))
                .Select(r => (r, CartJson.ReadDifferences(r.Differences)))
        ];
        if (returned.Length == 0)
            return [];

        // In one parameter, since twenty carts may hold more products than a statement takes parameters.
        Guid[] products = [.. returned.SelectMany(r => r.Differences).Select(d => d.Product.Value).Distinct()];
        Dictionary<Guid, ProductRow> named = (await connection.QueryAsync<ProductRow>(
                new CommandDefinition(
                    ProductsSql,
                    new { Products = JsonSerializer.Serialize(products), UnitsOfMeasure.Piece },
                    cancellationToken: ct)))
            .ToDictionary(p => p.ProductId);

        return
        [
            .. returned.Select(r => new ReturnedCartContents(
                r.Row.Id,
                r.Row.ReturnedAt,
                [
                    .. r.Differences.Select(d => new NamedDifference(
                        d,
                        named[d.Product.Value].Name,
                        named[d.Product.Value].Unit))
                ]))
        ];
    }

    private sealed record SharedRow(Guid Sender, string Currency, string Lines, DateTimeOffset ExpiresAt);

    private sealed record ReturnedRow(Guid Id, DateTimeOffset ReturnedAt, string Differences);

    private sealed record ProductRow(Guid ProductId, string? Name, string Unit);
}
