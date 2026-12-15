using System.Data;
using Common.Application;
using Dapper;
using Ordering.Application.Carts;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

internal sealed class SqlCartReader(IDbConnectionFactory connections) : ICartReader
{
    private const string CustomersSql =
        """
        SELECT
            Version,
            Currency,
            Lines,
            Codes,
            PostalCode = DestinationPostalCode,
            City = DestinationCity,
            Country = DestinationCountry,
            IsCopy = CONVERT(bit, IIF(SharedCartToken IS NULL, 0, 1))
        FROM ordering.Carts
        WHERE CustomerId = @Key;
        """;

    private const string VisitorsSql =
        """
        SELECT
            Version,
            Currency,
            Lines,
            Codes,
            PostalCode = DestinationPostalCode,
            City = DestinationCity,
            Country = DestinationCountry,
            IsCopy = CONVERT(bit, 0)
        FROM ordering.VisitorCarts
        WHERE TokenHash = @Key;
        """;

    public Task<CartContents?> GetAsync(CustomerId customer, CancellationToken ct) =>
        ReadAsync(CustomersSql, customer.Value, ct);

    public Task<CartContents?> GetAsync(VisitorCartKey visitor, CancellationToken ct) =>
        ReadAsync(VisitorsSql, Convert.FromHexString(visitor.Hash), ct);

    private async Task<CartContents?> ReadAsync(string sql, object key, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        CartRow? row = await connection.QuerySingleOrDefaultAsync<CartRow>(
            new CommandDefinition(sql, new { Key = key }, cancellationToken: ct));

        return row is null
            ? null
            : new CartContents(
                row.Version,
                row.Currency,
                CartJson.ReadLines(row.Lines),
                CartJson.ReadCodes(row.Codes),
                row is { PostalCode: { } postalCode, City: { } city, Country: { } country }
                    ? new CartDestination(postalCode, city, country)
                    : null,
                row.IsCopy);
    }

    private sealed record CartRow(
        long Version,
        string Currency,
        string Lines,
        string Codes,
        string? PostalCode,
        string? City,
        string? Country,
        bool IsCopy);
}
