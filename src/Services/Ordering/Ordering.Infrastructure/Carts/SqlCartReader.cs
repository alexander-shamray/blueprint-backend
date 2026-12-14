using System.Data;
using Common.Application;
using Dapper;
using Ordering.Application.Carts;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Carts;

internal sealed class SqlCartReader(IDbConnectionFactory connections) : ICartReader
{
    private const string Sql =
        """
        SELECT
            Version,
            Currency,
            Lines,
            Codes,
            PostalCode = DestinationPostalCode,
            City = DestinationCity,
            Country = DestinationCountry
        FROM ordering.Carts
        WHERE CustomerId = @CustomerId;
        """;

    public async Task<CartContents?> GetAsync(CustomerId customer, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        CartRow? row = await connection.QuerySingleOrDefaultAsync<CartRow>(
            new CommandDefinition(Sql, new { CustomerId = customer.Value }, cancellationToken: ct));

        return row is null
            ? null
            : new CartContents(
                row.Version,
                row.Currency,
                CartJson.ReadLines(row.Lines),
                CartJson.ReadCodes(row.Codes),
                row is { PostalCode: { } postalCode, City: { } city, Country: { } country }
                    ? new CartDestination(postalCode, city, country)
                    : null);
    }

    private sealed record CartRow(
        long Version,
        string Currency,
        string Lines,
        string Codes,
        string? PostalCode,
        string? City,
        string? Country);
}
